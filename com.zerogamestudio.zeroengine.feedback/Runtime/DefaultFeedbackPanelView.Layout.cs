using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Feedback
{
    public sealed partial class DefaultFeedbackPanelView
    {
        private static void RestoreMissingButtonSprite(Button button, Sprite fallback)
        {
            if (button != null && button.targetGraphic is Image img && img.sprite == null && fallback != null)
                img.sprite = fallback;
        }

        private void ClearExistingChildren()
        {
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                GameObject child = transform.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }
        }

        private void RebindSerializedPrefabRefs()
        {
            if (_backdropRoot == null)
                _backdropRoot = transform.Find("BlurredBackdrop") as RectTransform;
            if (_backdropRoot != null)
            {
                Transform imgTransform = _backdropRoot.Find("Image");
                if (imgTransform != null)
                {
                    _backdropImage = imgTransform.GetComponent<RawImage>();
                    _backdropAspectFitter = imgTransform.GetComponent<AspectRatioFitter>();
                }
            }
            if (_backdropTintImage == null)
            {
                Transform tint = transform.Find("BackdropTint");
                if (tint != null)
                    _backdropTintImage = tint.GetComponent<Image>();
            }
            if (_safeAreaRoot == null)
                _safeAreaRoot = transform.Find("SafeArea") as RectTransform;
            if (_safeAreaRoot != null)
            {
                _shadowRect = _safeAreaRoot.Find("PanelShadow") as RectTransform;
                if (_shadowRect != null)
                {
                    Image shadowImg = _shadowRect.GetComponent<Image>();
                    if (shadowImg != null && shadowImg.sprite == null)
                        shadowImg.sprite = FeedbackVisualResources.DropShadow;
                }
            }
            if (_panelRect != null)
            {
                Image panelImg = _panelRect.GetComponent<Image>();
                if (panelImg != null && panelImg.sprite == null)
                    panelImg.sprite = _theme.PanelSprite != null ? _theme.PanelSprite : FeedbackVisualResources.RoundedFill10;

                _titleText = _panelRect.Find("Header/Title")?.GetComponent<TMP_Text>();
                _closeIconButton = _panelRect.Find("Header/CloseIcon")?.GetComponent<Button>();
                _formTabButton = _panelRect.Find("Header/Tabs/FormTab")?.GetComponent<Button>();
                _historyTabButton = _panelRect.Find("Header/Tabs/HistoryTab")?.GetComponent<Button>();
                _formTabLabel = _formTabButton?.transform.Find("Label")?.GetComponent<TMP_Text>();
                _historyTabLabel = _historyTabButton?.transform.Find("Label")?.GetComponent<TMP_Text>();
                _formTabUnderline = _formTabButton?.transform.Find("Underline")?.GetComponent<Image>();
                _historyTabUnderline = _historyTabButton?.transform.Find("Underline")?.GetComponent<Image>();
                _formScrollRoot = _panelRect.Find("FormScroll") as RectTransform;
                _formScroll = _formScrollRoot?.GetComponent<ScrollRect>();
                _historyScrollRoot = _panelRect.Find("InlineHistoryScroll") as RectTransform;
                _historyScroll = _historyScrollRoot?.GetComponent<ScrollRect>();
                _historyContent = _panelRect.Find("InlineHistoryScroll/Viewport/Content") as RectTransform;
                _diagnosticNoticeText = _panelRect.Find("Footer/DiagnosticNotice")?.GetComponent<TMP_Text>();
                _attachmentGrid = _attachmentArea != null
                    ? _attachmentArea.Find("AttachmentThumbnails") as RectTransform
                    : null;
                _attachmentsLabel = _attachmentArea != null
                    ? _attachmentArea.Find("AttachmentsLabel")?.GetComponent<TMP_Text>()
                    : null;

                RestoreMissingButtonSprite(_closeIconButton, FeedbackVisualResources.RoundedFill4);
                RestoreMissingButtonSprite(_cancelButton, _theme.ButtonSprite != null ? _theme.ButtonSprite : FeedbackVisualResources.RoundedFill4);
                RestoreMissingButtonSprite(_sendButton, _theme.ButtonSprite != null ? _theme.ButtonSprite : FeedbackVisualResources.RoundedFill4);
            }

            if (Application.isPlaying && _panelRect != null)
            {
                var canvasGroup = GetComponent<CanvasGroup>();
                if (canvasGroup == null)
                    canvasGroup = gameObject.AddComponent<CanvasGroup>();
                var animator = GetComponent<FeedbackPanelAnimator>();
                if (animator == null)
                    animator = gameObject.AddComponent<FeedbackPanelAnimator>();
                animator.Configure(canvasGroup, _panelRect, _formScroll);
            }

            UpdateBackdropTint();
            ApplySafeArea();
        }

        private void BuildLayout()
        {
            _built = true;
            TMP_FontAsset font = FeedbackVisualResources.ResolveFont(_theme, Language);

            var overlay = GetComponent<Image>();
            if (overlay == null)
                overlay = gameObject.AddComponent<Image>();
            overlay.color = Color.clear;
            overlay.raycastTarget = true;

            BuildBackdropLayers();

            var canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
                canvasGroup = gameObject.AddComponent<CanvasGroup>();

            _safeAreaRoot = CreateRect("SafeArea", transform);
            Stretch(_safeAreaRoot);

            float panelLum = _theme.PanelColor.r * 0.299f + _theme.PanelColor.g * 0.587f + _theme.PanelColor.b * 0.114f;
            bool isLightPanel = panelLum > 0.65f;

            _shadowRect = CreateRect("PanelShadow", _safeAreaRoot);
            _shadowRect.anchorMin = _shadowRect.anchorMax = _shadowRect.pivot = new Vector2(0.5f, 0.5f);
            _shadowRect.sizeDelta = new Vector2(DefaultPanelWidth + 44f, DefaultPanelHeight + 44f);
            var shadowImage = _shadowRect.gameObject.AddComponent<Image>();
            shadowImage.sprite = FeedbackVisualResources.DropShadow;
            shadowImage.type = Image.Type.Sliced;
            shadowImage.color = new Color(1f, 1f, 1f, isLightPanel ? 0.62f : 1f);
            shadowImage.raycastTarget = false;

            _panelRect = CreateRect("Panel", _safeAreaRoot);
            _panelRect.anchorMin = _panelRect.anchorMax = _panelRect.pivot = new Vector2(0.5f, 0.5f);
            _panelRect.sizeDelta = new Vector2(DefaultPanelWidth, DefaultPanelHeight);

            var panelImage = _panelRect.gameObject.AddComponent<Image>();
            panelImage.sprite = _theme.PanelSprite != null ? _theme.PanelSprite : FeedbackVisualResources.RoundedFill10;
            panelImage.type = Image.Type.Sliced;
            panelImage.color = _theme.PanelColor;

            BuildHeader(_panelRect, font);
            AddDivider(_panelRect, -64f, topAnchored: true);

            BuildFormBody(_panelRect, font);
            BuildInlineHistoryBody(_panelRect);

            AddDivider(_panelRect, 66f, topAnchored: false);
            BuildFooter(_panelRect, font);

            FeedbackHistoryCardBuilder.AddBorderOverlay(
                _panelRect,
                _theme.PanelSprite != null ? FeedbackVisualResources.RoundedBorder4 : FeedbackVisualResources.RoundedBorder10,
                _theme.BorderColor);

            RectTransform topHighlight = CreateRect("TopHighlight", _panelRect);
            topHighlight.anchorMin = new Vector2(0f, 1f);
            topHighlight.anchorMax = Vector2.one;
            topHighlight.pivot = new Vector2(0.5f, 1f);
            topHighlight.offsetMin = new Vector2(10f, -1f);
            topHighlight.offsetMax = new Vector2(-10f, 0f);
            var topHighlightImg = topHighlight.gameObject.AddComponent<Image>();
            topHighlightImg.color = isLightPanel
                ? new Color(1f, 1f, 1f, 0.55f)
                : new Color(1f, 1f, 1f, 0.08f);
            topHighlightImg.raycastTarget = false;

            if (Application.isPlaying)
            {
                var animator = GetComponent<FeedbackPanelAnimator>();
                if (animator == null)
                    animator = gameObject.AddComponent<FeedbackPanelAnimator>();
                animator.Configure(canvasGroup, _panelRect, _formScroll);
            }

            ApplySafeArea();
        }

        internal bool TryApplyBlurredBackdropFromFile(string path)
        {
            if (_configuration == null || _configuration.BackdropMode != FeedbackBackdropMode.BlurredScreen)
                return false;

            Texture2D blurred = FeedbackScreenshotService.LoadBlurredBackdropTexture(
                path,
                _theme != null ? _theme.BackdropBlurStrength : 0.42f,
                _theme != null ? _theme.BackdropDesaturation : 0.62f);
            if (blurred == null)
                return false;

            ApplyBackdropTexture(blurred);
            return true;
        }

        internal void ApplyBackdropTexture(Texture2D texture)
        {
            if (texture == null || _configuration == null || _configuration.BackdropMode != FeedbackBackdropMode.BlurredScreen ||
                _backdropRoot == null || _backdropImage == null)
            {
                FeedbackScreenshotService.DestroyTextureSafe(texture);
                return;
            }

            ReleaseBackdropTexture();
            _backdropTexture = texture;
            _backdropImage.texture = texture;
            if (_backdropAspectFitter != null && texture.height > 0)
                _backdropAspectFitter.aspectRatio = texture.width / (float)texture.height;
            _backdropRoot.gameObject.SetActive(true);
            UpdateBackdropTint();
        }

        private void BuildBackdropLayers()
        {
            _backdropRoot = CreateRect("BlurredBackdrop", transform);
            Stretch(_backdropRoot);
            _backdropRoot.gameObject.AddComponent<RectMask2D>();
            _backdropRoot.gameObject.SetActive(false);

            RectTransform imageRect = CreateRect("Image", _backdropRoot);
            Stretch(imageRect);
            _backdropImage = imageRect.gameObject.AddComponent<RawImage>();
            _backdropImage.color = Color.white;
            _backdropImage.raycastTarget = false;
            _backdropAspectFitter = imageRect.gameObject.AddComponent<AspectRatioFitter>();
            _backdropAspectFitter.aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;
            _backdropAspectFitter.aspectRatio = 16f / 9f;

            RectTransform tintRect = CreateRect("BackdropTint", transform);
            Stretch(tintRect);
            _backdropTintImage = tintRect.gameObject.AddComponent<Image>();
            _backdropTintImage.raycastTarget = false;
            UpdateBackdropTint();
        }

        private void UpdateBackdropTint()
        {
            if (_backdropTintImage == null || _theme == null)
                return;

            FeedbackBackdropMode mode = _configuration != null ? _configuration.BackdropMode : FeedbackBackdropMode.BlurredScreen;
            switch (mode)
            {
                case FeedbackBackdropMode.Transparent:
                    _backdropTintImage.color = Color.clear;
                    break;
                case FeedbackBackdropMode.BlurredScreen:
                    _backdropTintImage.color = HasBlurredBackdrop ? _theme.BlurredOverlayColor : _theme.OverlayColor;
                    break;
                case FeedbackBackdropMode.Dim:
                default:
                    _backdropTintImage.color = _theme.OverlayColor;
                    break;
            }
        }

        private void ReleaseBackdropTexture()
        {
            if (_backdropImage != null)
                _backdropImage.texture = null;
            if (_backdropRoot != null)
                _backdropRoot.gameObject.SetActive(false);
            if (_backdropTexture != null)
            {
                FeedbackScreenshotService.DestroyTextureSafe(_backdropTexture);
                _backdropTexture = null;
            }
            UpdateBackdropTint();
        }

        private void BuildHeader(RectTransform panel, TMP_FontAsset font)
        {
            RectTransform header = CreateRect("Header", panel);
            header.anchorMin = new Vector2(0f, 1f);
            header.anchorMax = Vector2.one;
            header.pivot = new Vector2(0.5f, 1f);
            header.offsetMin = new Vector2(0f, -64f);
            header.offsetMax = Vector2.zero;

            var hLayout = header.gameObject.AddComponent<HorizontalLayoutGroup>();
            hLayout.padding = new RectOffset(28, 18, 0, 0);
            hLayout.spacing = 14f;
            hLayout.childAlignment = TextAnchor.MiddleLeft;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = false;
            hLayout.childForceExpandHeight = false;

            Sprite brandLogo = _configuration.BrandLogo != null ? _configuration.BrandLogo : _theme.BrandLogo;
            if (brandLogo != null)
            {
                float aspect = brandLogo.rect.height > 0f ? brandLogo.rect.width / brandLogo.rect.height : 1f;
                float logoHeight = 24f;
                float logoWidth = Mathf.Clamp(logoHeight * aspect, 18f, 112f);

                RectTransform logoRect = CreateRect("BrandLogo", header);
                var logoImg = logoRect.gameObject.AddComponent<Image>();
                logoImg.sprite = brandLogo;
                logoImg.preserveAspect = true;
                logoImg.raycastTarget = false;
                var logoLe = logoRect.gameObject.AddComponent<LayoutElement>();
                logoLe.minWidth = logoWidth;
                logoLe.preferredWidth = logoWidth;
                logoLe.minHeight = logoHeight;
                logoLe.preferredHeight = logoHeight;
                logoLe.flexibleWidth = 0f;

                RectTransform vSep = CreateRect("BrandDivider", header);
                var vSepImg = vSep.gameObject.AddComponent<Image>();
                vSepImg.color = _theme.BorderColor;
                vSepImg.raycastTarget = false;
                var vSepLe = vSep.gameObject.AddComponent<LayoutElement>();
                vSepLe.minWidth = 1f;
                vSepLe.preferredWidth = 1f;
                vSepLe.minHeight = 16f;
                vSepLe.preferredHeight = 16f;
                vSepLe.flexibleWidth = 0f;
            }

            _titleText = CreateText("Title", header, font, 21f, _theme.TextColor, TextAlignmentOptions.MidlineLeft);
            _titleText.fontStyle = FontStyles.Bold;
            _titleText.textWrappingMode = TextWrappingModes.NoWrap;
            _titleText.overflowMode = ResolveEllipsisOverflowMode(font);
            var titleLe = _titleText.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;
            titleLe.minWidth = 100f;

            RectTransform nav = CreateRect("Tabs", header);
            var navLayout = nav.gameObject.AddComponent<HorizontalLayoutGroup>();
            navLayout.spacing = 20f;
            navLayout.childAlignment = TextAnchor.MiddleRight;
            navLayout.childControlWidth = true;
            navLayout.childControlHeight = true;
            navLayout.childForceExpandWidth = false;
            navLayout.childForceExpandHeight = false;
            nav.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;

            _formTabButton = CreateUnderlineTabButton("FormTab", nav, font, out _formTabLabel, out _formTabUnderline);
            _historyTabButton = CreateUnderlineTabButton("HistoryTab", nav, font, out _historyTabLabel, out _historyTabUnderline);

            // 36x36 comfortable hit target around crisp 12x12 visual × glyph
            RectTransform closeRect = CreateRect("CloseIcon", header);
            var closeBg = closeRect.gameObject.AddComponent<Image>();
            closeBg.sprite = FeedbackVisualResources.RoundedFill4;
            closeBg.type = Image.Type.Sliced;
            closeBg.color = Color.white;

            _closeIconButton = closeRect.gameObject.AddComponent<Button>();
            _closeIconButton.targetGraphic = closeBg;
            Color transparentPanel = new Color(_theme.SurfaceColor.r, _theme.SurfaceColor.g, _theme.SurfaceColor.b, 0f);
            _closeIconButton.colors = new ColorBlock
            {
                normalColor = transparentPanel,
                highlightedColor = _theme.SurfaceColor,
                pressedColor = Color.Lerp(_theme.SurfaceColor, Color.black, 0.12f),
                selectedColor = _theme.SurfaceColor,
                disabledColor = transparentPanel,
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            closeBg.CrossFadeColor(transparentPanel, 0f, ignoreTimeScale: true, useAlpha: true);
            _closeIconButton.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            var closeLe = closeRect.gameObject.AddComponent<LayoutElement>();
            closeLe.minWidth = 36f;
            closeLe.preferredWidth = 36f;
            closeLe.minHeight = 36f;
            closeLe.preferredHeight = 36f;

            RectTransform xRect = CreateRect("Icon", closeRect);
            xRect.anchorMin = xRect.anchorMax = new Vector2(0.5f, 0.5f);
            xRect.sizeDelta = new Vector2(12f, 12f);
            var xImg = xRect.gameObject.AddComponent<Image>();
            xImg.sprite = FeedbackVisualResources.GetIcon(FeedbackIconId.Close);
            xImg.color = _theme.MutedTextColor;
            xImg.raycastTarget = false;
        }

        private Button CreateUnderlineTabButton(
            string name,
            RectTransform parent,
            TMP_FontAsset font,
            out TMP_Text label,
            out Image underline)
        {
            RectTransform rect = CreateRect(name, parent);
            var hitTarget = rect.gameObject.AddComponent<Image>();
            hitTarget.color = Color.clear;

            var vLayout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            vLayout.padding = new RectOffset(4, 4, 8, 6);
            vLayout.spacing = 4f;
            vLayout.childAlignment = TextAnchor.MiddleCenter;
            vLayout.childControlWidth = true;
            vLayout.childControlHeight = true;
            vLayout.childForceExpandWidth = true;
            vLayout.childForceExpandHeight = false;
            rect.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;

            label = CreateText("Label", rect, font, 14f, Color.white, TextAlignmentOptions.Center);
            label.textWrappingMode = TextWrappingModes.NoWrap;

            var btn = rect.gameObject.AddComponent<Button>();
            btn.targetGraphic = label;
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            RectTransform lineRect = CreateRect("Underline", rect);
            underline = lineRect.gameObject.AddComponent<Image>();
            underline.color = _theme.AccentColor;
            underline.raycastTarget = false;
            var lineLe = lineRect.gameObject.AddComponent<LayoutElement>();
            lineLe.minHeight = 2f;
            lineLe.preferredHeight = 2f;

            return btn;
        }

        private void BuildFormBody(RectTransform panel, TMP_FontAsset font)
        {
            _formScrollRoot = CreateRect("FormScroll", panel);
            _formScrollRoot.anchorMin = Vector2.zero;
            _formScrollRoot.anchorMax = Vector2.one;
            _formScrollRoot.offsetMin = new Vector2(0f, 67f);
            _formScrollRoot.offsetMax = new Vector2(0f, -65f);

            _formScroll = _formScrollRoot.gameObject.AddComponent<ScrollRect>();
            _formScroll.horizontal = false;
            _formScroll.vertical = true;
            _formScroll.scrollSensitivity = 32f;
            _formScroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewport = CreateRect("Viewport", _formScrollRoot);
            Stretch(viewport);
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = Color.clear;
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            _formScroll.viewport = viewport;

            RectTransform content = CreateRect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = Vector2.zero;
            content.offsetMax = Vector2.zero;

            var contentLayout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            contentLayout.padding = new RectOffset(28, 28, 22, 22);
            contentLayout.spacing = 12f;
            contentLayout.childControlHeight = true;
            contentLayout.childControlWidth = true;
            contentLayout.childForceExpandHeight = false;
            contentLayout.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _formScroll.content = content;

            BuildCategorySegmentedBar(content, font);

            // 1. Description label + counter
            RectTransform descHeader = CreateRect("DescriptionHeader", content);
            var dhLayout = descHeader.gameObject.AddComponent<HorizontalLayoutGroup>();
            dhLayout.childAlignment = TextAnchor.LowerLeft;
            dhLayout.childControlWidth = true;
            dhLayout.childControlHeight = true;
            dhLayout.childForceExpandWidth = false;
            dhLayout.childForceExpandHeight = false;
            descHeader.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

            _descriptionLabel = CreateText("DescriptionLabel", descHeader, font, 14.5f, _theme.TextColor, TextAlignmentOptions.BottomLeft);
            _descriptionLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _descriptionCounter = CreateText("Counter", descHeader, font, 13f, _theme.MutedTextColor, TextAlignmentOptions.BottomRight);
            _descriptionCounter.textWrappingMode = TextWrappingModes.NoWrap;

            // 2. Description input — MUST remain a direct child of Content named "Description"
            _descriptionInput = CreateInput("Description", content, font, multiline: true, preferredHeight: 170f);

            // 3. Contact group
            RectTransform contactGroup = CreateRect("ContactSection", content);
            var contactLayout = contactGroup.gameObject.AddComponent<VerticalLayoutGroup>();
            contactLayout.padding = new RectOffset(0, 0, 8, 0);
            contactLayout.spacing = 7f;
            contactLayout.childControlWidth = true;
            contactLayout.childForceExpandWidth = true;
            contactLayout.childControlHeight = true;
            contactLayout.childForceExpandHeight = false;

            _contactLabel = CreateText("ContactLabel", contactGroup, font, 14.5f, _theme.TextColor, TextAlignmentOptions.MidlineLeft);
            _contactLabel.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

            _contactInput = CreateInput("Contact", contactGroup, font, multiline: false, preferredHeight: 46f);

            // 4. Intuitive thumbnail + "+" add-slot section
            BuildAttachmentSection(content, font);
        }

        private void BuildCategorySegmentedBar(RectTransform content, TMP_FontAsset font)
        {
            _categorySection = CreateRect("CategorySection", content);
            var barBg = _categorySection.gameObject.AddComponent<Image>();
            barBg.sprite = FeedbackVisualResources.RoundedFill4;
            barBg.type = Image.Type.Sliced;
            barBg.color = _theme.InputColor;
            barBg.raycastTarget = false;
            _categorySection.gameObject.AddComponent<LayoutElement>().preferredHeight = 38f;

            var rowLayout = _categorySection.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(1, 1, 1, 1);
            rowLayout.spacing = 0f;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            for (int i = 0; i < 4; i++)
            {
                if (i > 0)
                {
                    RectTransform sep = CreateRect("Sep_" + i, _categorySection);
                    var sepImg = sep.gameObject.AddComponent<Image>();
                    sepImg.color = _theme.BorderColor;
                    sepImg.raycastTarget = false;
                    var sepLe = sep.gameObject.AddComponent<LayoutElement>();
                    sepLe.minWidth = 1f;
                    sepLe.preferredWidth = 1f;
                    sepLe.flexibleWidth = 0f;
                }

                FeedbackCategory cat = (FeedbackCategory)i;
                RectTransform cell = CreateRect("Category_" + cat, _categorySection);
                var bg = cell.gameObject.AddComponent<Image>();
                bg.color = Color.white;
                cell.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                var btn = cell.gameObject.AddComponent<Button>();
                btn.targetGraphic = bg;
                btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };
                FeedbackCategory captured = cat;
                btn.onClick.AddListener(() =>
                {
                    if (IsBusy)
                        return;
                    _selectedCategory = captured;
                    FeedbackPanel.SafeInvokeSound(_configuration, FeedbackSoundEvent.Click);
                    UpdateCategoryVisuals();
                });

                TMP_Text label = CreateText("Label", cell, font, 14f, _theme.MutedTextColor, TextAlignmentOptions.Center);
                Stretch(label.rectTransform, new Vector2(8f, 0f), new Vector2(-8f, 0f));
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.overflowMode = ResolveEllipsisOverflowMode(font);

                _categoryButtons[i] = btn;
                _categoryTexts[i] = label;
            }

            FeedbackHistoryCardBuilder.AddBorderOverlay(
                _categorySection,
                FeedbackVisualResources.RoundedBorder4,
                _theme.BorderColor);
        }

        private void BuildAttachmentSection(RectTransform content, TMP_FontAsset font)
        {
            _attachmentArea = CreateRect("Attachments", content);
            var attachmentLayout = _attachmentArea.gameObject.AddComponent<VerticalLayoutGroup>();
            attachmentLayout.padding = new RectOffset(0, 0, 8, 0);
            attachmentLayout.spacing = 8f;
            attachmentLayout.childControlWidth = true;
            attachmentLayout.childForceExpandWidth = true;
            attachmentLayout.childControlHeight = true;
            attachmentLayout.childForceExpandHeight = false;

            _attachmentsLabel = CreateText("AttachmentsLabel", _attachmentArea, font, 14.5f, _theme.TextColor, TextAlignmentOptions.MidlineLeft);
            _attachmentsLabel.gameObject.AddComponent<LayoutElement>().preferredHeight = 20f;

            _attachmentGrid = CreateRect("AttachmentThumbnails", _attachmentArea);
            var gridLayout = _attachmentGrid.gameObject.AddComponent<HorizontalLayoutGroup>();
            gridLayout.spacing = 14f;
            gridLayout.childAlignment = TextAnchor.UpperLeft;
            gridLayout.childControlWidth = true;
            gridLayout.childControlHeight = true;
            gridLayout.childForceExpandWidth = false;
            gridLayout.childForceExpandHeight = false;
            _attachmentGrid.gameObject.AddComponent<LayoutElement>().preferredHeight = 150f;

            _attachmentSummary = CreateText("AttachmentSummary", _attachmentArea, font, 12f, _theme.MutedTextColor, TextAlignmentOptions.TopLeft);
            _attachmentSummary.gameObject.SetActive(false);
        }

        private void BuildInlineHistoryBody(RectTransform panel)
        {
            _historyScrollRoot = CreateRect("InlineHistoryScroll", panel);
            _historyScrollRoot.anchorMin = Vector2.zero;
            _historyScrollRoot.anchorMax = Vector2.one;
            _historyScrollRoot.offsetMin = new Vector2(0f, 67f);
            _historyScrollRoot.offsetMax = new Vector2(0f, -65f);

            _historyScroll = _historyScrollRoot.gameObject.AddComponent<ScrollRect>();
            _historyScroll.horizontal = false;
            _historyScroll.vertical = true;
            _historyScroll.scrollSensitivity = 32f;
            _historyScroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewport = CreateRect("Viewport", _historyScrollRoot);
            Stretch(viewport);
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = Color.clear;
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();
            _historyScroll.viewport = viewport;

            _historyContent = CreateRect("Content", viewport);
            _historyContent.anchorMin = new Vector2(0f, 1f);
            _historyContent.anchorMax = Vector2.one;
            _historyContent.pivot = new Vector2(0.5f, 1f);
            _historyContent.offsetMin = Vector2.zero;
            _historyContent.offsetMax = Vector2.zero;

            var layout = _historyContent.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 0f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            _historyContent.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _historyScroll.content = _historyContent;

            _historyScrollRoot.gameObject.SetActive(false);
        }

        private void BuildFooter(RectTransform panel, TMP_FontAsset font)
        {
            RectTransform footer = CreateRect("Footer", panel);
            footer.anchorMin = Vector2.zero;
            footer.anchorMax = new Vector2(1f, 0f);
            footer.pivot = new Vector2(0.5f, 0f);
            footer.offsetMin = new Vector2(28f, 0f);
            footer.offsetMax = new Vector2(-28f, 66f);

            var footerLayout = footer.gameObject.AddComponent<HorizontalLayoutGroup>();
            footerLayout.spacing = 10f;
            footerLayout.childAlignment = TextAnchor.MiddleRight;
            footerLayout.childControlWidth = true;
            footerLayout.childControlHeight = true;
            footerLayout.childForceExpandWidth = false;
            footerLayout.childForceExpandHeight = false;

            // Quiet diagnostic-data disclosure caption on the left side of the footer bar.
            _diagnosticNoticeText = CreateText(
                "DiagnosticNotice",
                footer,
                font,
                12.5f,
                _theme.MutedTextColor,
                TextAlignmentOptions.MidlineLeft);
            _diagnosticNoticeText.textWrappingMode = TextWrappingModes.NoWrap;
            _diagnosticNoticeText.overflowMode = ResolveEllipsisOverflowMode(font);
            var noticeLe = _diagnosticNoticeText.gameObject.AddComponent<LayoutElement>();
            noticeLe.flexibleWidth = 1f;
            noticeLe.minWidth = 80f;
            noticeLe.preferredHeight = 36f;

            _cancelButton = CreateFooterButton(
                "Cancel",
                footer,
                font,
                fillColor: _theme.SecondaryColor,
                borderColor: _theme.BorderColor,
                textColor: _theme.TextColor,
                minWidth: 86f,
                isPrimary: false);

            Color primaryTextColor = FeedbackVisualResources.GetContrastTextColor(_theme.PrimaryColor);
            _sendButton = CreateFooterButton(
                "Send",
                footer,
                font,
                fillColor: _theme.PrimaryColor,
                borderColor: Color.clear,
                textColor: primaryTextColor,
                minWidth: 86f,
                isPrimary: true);
        }

        private Button CreateFooterButton(
            string name,
            RectTransform parent,
            TMP_FontAsset font,
            Color fillColor,
            Color borderColor,
            Color textColor,
            float minWidth,
            bool isPrimary)
        {
            RectTransform rect = CreateRect(name, parent);
            var bg = rect.gameObject.AddComponent<Image>();
            bg.sprite = _theme.ButtonSprite != null ? _theme.ButtonSprite : FeedbackVisualResources.RoundedFill4;
            bg.type = Image.Type.Sliced;
            bg.color = Color.white;
            if (borderColor.a > 0.01f)
                FeedbackHistoryCardBuilder.AddBorderOverlay(rect, FeedbackVisualResources.RoundedBorder4, borderColor);

            var btn = rect.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            FeedbackVisualResources.ApplyButtonColors(btn, fillColor, isPrimary);
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            var hLayout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            hLayout.padding = new RectOffset(20, 20, 0, 0);
            hLayout.childAlignment = TextAnchor.MiddleCenter;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = false;
            hLayout.childForceExpandHeight = false;

            var le = rect.gameObject.AddComponent<LayoutElement>();
            le.minWidth = minWidth;
            le.preferredHeight = 38f;

            TMP_Text label = CreateText("Label", rect, font, 14.5f, textColor, TextAlignmentOptions.Center);
            label.textWrappingMode = TextWrappingModes.NoWrap;
            return btn;
        }

        private TMP_InputField CreateInput(
            string name,
            Transform parent,
            TMP_FontAsset font,
            bool multiline,
            float preferredHeight)
        {
            RectTransform root = CreateRect(name, parent);
            // Keep inactive until textViewport/textComponent are wired so TMP_InputField.OnEnable()
            // creates its Caret (TMP_SelectionCaret / CanvasRenderer) and registers text dirty callbacks.
            root.gameObject.SetActive(false);
            var background = root.gameObject.AddComponent<Image>();
            background.sprite = FeedbackVisualResources.RoundedFill4;
            background.type = Image.Type.Sliced;
            background.color = _theme.InputColor;
            root.gameObject.AddComponent<LayoutElement>().preferredHeight = preferredHeight;

            Image border = FeedbackHistoryCardBuilder.AddBorderOverlay(
                root, FeedbackVisualResources.RoundedBorder4, _theme.BorderColor);
            FeedbackInputFocusRing focusRing = null;
            if (Application.isPlaying)
            {
                focusRing = root.gameObject.AddComponent<FeedbackInputFocusRing>();
                focusRing.Configure(border, _theme.BorderColor, _theme.FocusBorderColor);
            }

            RectTransform viewport = CreateRect("Text Area", root);
            Stretch(
                viewport,
                multiline ? new Vector2(16f, 14f) : new Vector2(16f, 8f),
                multiline ? new Vector2(-16f, -14f) : new Vector2(-16f, -8f));
            viewport.gameObject.AddComponent<RectMask2D>();

            TextAlignmentOptions align = multiline ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
            Color placeholderColor = new Color(_theme.MutedTextColor.r, _theme.MutedTextColor.g, _theme.MutedTextColor.b, 0.65f);

            TMP_Text placeholder = CreateText("Placeholder", viewport, font, 15.5f, placeholderColor, align);
            Stretch(placeholder.rectTransform);
            placeholder.textWrappingMode = multiline ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;

            TMP_Text text = CreateText("Text", viewport, font, 15.5f, _theme.TextColor, align);
            Stretch(text.rectTransform);
            text.lineSpacing = multiline ? 6f : 0f;
            text.textWrappingMode = multiline ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;

            var input = root.gameObject.AddComponent<TMP_InputField>();
            input.textViewport = viewport;
            input.textComponent = text;
            input.placeholder = placeholder;
            input.richText = false;
            input.caretColor = _theme.TextColor;
            input.customCaretColor = true;
            input.caretWidth = 2;
            input.onFocusSelectAll = false;
            input.restoreOriginalTextOnEscape = false;
            input.selectionColor = new Color(_theme.TextColor.r, _theme.TextColor.g, _theme.TextColor.b, 0.24f);
            input.lineType = multiline
                ? TMP_InputField.LineType.MultiLineNewline
                : TMP_InputField.LineType.SingleLine;
            input.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            if (focusRing != null)
            {
                input.onSelect.AddListener(_ => focusRing.SetFocused(true));
                input.onDeselect.AddListener(_ => focusRing.SetFocused(false));
            }
            root.gameObject.SetActive(true);
            return input;
        }

        private void AddDivider(RectTransform panel, float yOffset, bool topAnchored)
        {
            RectTransform line = CreateRect("Divider", panel);
            line.anchorMin = new Vector2(0f, topAnchored ? 1f : 0f);
            line.anchorMax = new Vector2(1f, topAnchored ? 1f : 0f);
            line.offsetMin = new Vector2(0f, topAnchored ? yOffset - 1f : yOffset);
            line.offsetMax = new Vector2(0f, topAnchored ? yOffset : yOffset + 1f);
            var img = line.gameObject.AddComponent<Image>();
            img.color = _theme.BorderColor;
            img.raycastTarget = false;
        }

        private void ApplySafeArea()
        {
            if (FeedbackPanelLayoutUtilities.ApplyResponsiveSafeArea(
                    this,
                    _safeAreaRoot,
                    _panelRect,
                    _shadowRect,
                    DefaultPanelWidth,
                    DefaultPanelHeight,
                    ref _lastSafeArea,
                    ref _lastParentSize,
                    out float prevW,
                    out float targetW))
            {
                if (Mathf.Abs(targetW - prevW) > 12f && _attachmentGrid != null)
                    RebuildAttachmentPreviews();
            }
        }

        internal static TextOverflowModes ResolveEllipsisOverflowMode(TMP_FontAsset font)
        {
            TMP_Settings settings = TMP_Settings.instance;
            TMP_FontAsset defaultFont = settings != null ? TMP_Settings.defaultFontAsset : null;
            TMP_FontAsset effective = font != null ? font : defaultFont;
            if (effective == null)
                return TextOverflowModes.Truncate;

            try
            {
                if (TMP_FontAssetUtilities.GetCharacterFromFontAsset(
                        0x2026u, effective, includeFallbacks: true, FontStyles.Normal, FontWeight.Regular, out _) != null)
                    return TextOverflowModes.Ellipsis;

                var globalFallbacks = settings != null ? TMP_Settings.fallbackFontAssets : null;
                if (globalFallbacks != null && globalFallbacks.Count > 0 &&
                    TMP_FontAssetUtilities.GetCharacterFromFontAssets(
                        0x2026u, effective, globalFallbacks, includeFallbacks: true, FontStyles.Normal, FontWeight.Regular, out _) != null)
                    return TextOverflowModes.Ellipsis;

                if (defaultFont != null && defaultFont != effective &&
                    TMP_FontAssetUtilities.GetCharacterFromFontAsset(
                        0x2026u, defaultFont, includeFallbacks: true, FontStyles.Normal, FontWeight.Regular, out _) != null)
                    return TextOverflowModes.Ellipsis;
            }
            catch
            {
                // Uninitialized or partially constructed TMP_FontAsset (e.g. synthetic test fonts).
                return TextOverflowModes.Truncate;
            }

            return TextOverflowModes.Truncate;
        }

        private static TMP_Text CreateText(
            string name,
            Transform parent,
            TMP_FontAsset font,
            float fontSize,
            Color color,
            TextAlignmentOptions alignment)
        {
            RectTransform rect = CreateRect(name, parent);
            var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null)
                text.font = font;
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = alignment;
            text.richText = false;
            text.raycastTarget = false;
            text.textWrappingMode = TextWrappingModes.Normal;
            return text;
        }

        private static RectTransform CreateRect(string name, Transform parent)
        {
            var child = new GameObject(name, typeof(RectTransform));
            var rect = child.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Stretch(
            RectTransform rect,
            Vector2? offsetMin = null,
            Vector2? offsetMax = null)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = offsetMin ?? Vector2.zero;
            rect.offsetMax = offsetMax ?? Vector2.zero;
        }
    }
}
