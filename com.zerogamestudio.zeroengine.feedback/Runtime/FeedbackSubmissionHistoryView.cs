using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZGS.Analytics;

namespace ZeroEngine.Feedback
{
    /// <summary>
    /// Shared Stitch Charcoal-Utility flat submission-history list builder used by both
    /// <see cref="FeedbackSubmissionHistoryView"/> and the inline History tab of
    /// <see cref="DefaultFeedbackPanelView"/>.
    /// </summary>
    internal static class FeedbackHistoryCardBuilder
    {
        internal static void Populate(
            MonoBehaviour coroutineHost,
            RectTransform content,
            FeedbackUiConfiguration configuration,
            FeedbackUiTheme theme,
            string language,
            FeedbackSubmissionResult? localFailure,
            Dictionary<string, Button> copyButtons,
            Dictionary<string, Button> retryButtons,
            Action onRetryTriggered)
        {
            if (content == null)
                return;

            TMP_FontAsset font = FeedbackVisualResources.ResolveFont(theme, language);
            IReadOnlyList<FeedbackSubmissionStatus> records = FeedbackSubmissionService.GetRecentSubmissions();
            bool hasLocalFailure = localFailure.HasValue &&
                                   !localFailure.Value.AcceptedLocally &&
                                   localFailure.Value.Failure != FeedbackSubmissionFailure.None;

            int rowIndex = 0;
            if (hasLocalFailure)
            {
                FeedbackSubmissionResult failed = localFailure.Value;
                AddRow(
                    coroutineHost,
                    content,
                    configuration,
                    theme,
                    font,
                    language,
                    FailureTitle(failed.FailureCode, language),
                    string.Empty,
                    failed.SubmissionId,
                    FailureHint(failed.FailureCode, language),
                    retry: false,
                    dotColor: theme.DangerColor,
                    showTopDivider: false,
                    copyButtons,
                    retryButtons,
                    onRetryTriggered);
                rowIndex++;
            }

            if (records.Count == 0 && !hasLocalFailure)
            {
                BuildEmptyState(content, theme, font, language);
                return;
            }

            foreach (FeedbackSubmissionStatus record in records)
            {
                ResolveStatusVisuals(record, theme, language, out string statusText, out Color dotColor);

                string dateText = record.CreatedAt > 0 && record.CreatedAt < 253402300799
                    ? DateTimeOffset.FromUnixTimeSeconds(record.CreatedAt).LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    : string.Empty;

                string explanation = BuildExplanation(record, language);
                bool canRetry = record.State != FeedbackDeliveryState.Received &&
                                record.State != FeedbackDeliveryState.Stopped;

                AddRow(
                    coroutineHost,
                    content,
                    configuration,
                    theme,
                    font,
                    language,
                    statusText,
                    dateText,
                    record.SubmissionId,
                    explanation,
                    canRetry,
                    dotColor,
                    showTopDivider: rowIndex > 0,
                    copyButtons,
                    retryButtons,
                    onRetryTriggered);
                rowIndex++;
            }
        }

        internal static string FailureTitle(string code, string language)
        {
            string label = FeedbackTextCatalog.ResolveSubmissionStatus(FeedbackTextId.UploadFailed, language);
            if (string.IsNullOrEmpty(code))
                return label;
            return label + (language != null && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                ? "（" + code + "）"
                : " (" + code + ")");
        }

        internal static string FailureHint(string code, string language)
        {
            FeedbackDetailTextId id;
            switch (code)
            {
                case FeedbackFailureCodes.Certificate: id = FeedbackDetailTextId.Connection; break;
                case FeedbackFailureCodes.QueuePersistence: id = FeedbackDetailTextId.Storage; break;
                case FeedbackFailureCodes.FileRead: id = FeedbackDetailTextId.File; break;
                case FeedbackFailureCodes.QueueFull: id = FeedbackDetailTextId.QueueFull; break;
                case "F413": id = FeedbackDetailTextId.TooLarge; break;
                case FeedbackFailureCodes.Connection:
                case FeedbackFailureCodes.Timeout:
                case FeedbackFailureCodes.ResponseProcessing:
                case FeedbackFailureCodes.TransientTlsHandshake: id = FeedbackDetailTextId.Saved; break;
                default: id = FeedbackDetailTextId.Server; break;
            }
            return FeedbackTextCatalog.ResolveDetail(id, language);
        }

        private static void ResolveStatusVisuals(
            FeedbackSubmissionStatus record,
            FeedbackUiTheme theme,
            string language,
            out string statusText,
            out Color dotColor)
        {
            switch (record.State)
            {
                case FeedbackDeliveryState.Received:
                    statusText = FeedbackTextCatalog.ResolveSubmissionStatus(FeedbackTextId.Uploaded, language);
                    dotColor = theme.SuccessColor;
                    break;

                case FeedbackDeliveryState.Failed:
                    statusText = FailureTitle(record.FailureCode, language);
                    dotColor = theme.DangerColor;
                    break;

                case FeedbackDeliveryState.NeedsAction:
                    // NeedsAction can still recover automatically later; do not mislabel as confirmed failure.
                    statusText = FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Pending, language);
                    dotColor = theme.WarningColor;
                    break;

                case FeedbackDeliveryState.Uploading:
                    statusText = FeedbackTextCatalog.ResolveSubmissionStatus(FeedbackTextId.Uploading, language);
                    dotColor = theme.TextColor;
                    break;

                case FeedbackDeliveryState.Retrying:
                    statusText = FeedbackTextCatalog.ResolveSubmissionStatus(FeedbackTextId.Retrying, language);
                    dotColor = theme.WarningColor;
                    break;

                case FeedbackDeliveryState.Stopped:
                    statusText = FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Stopped, language);
                    dotColor = theme.MutedTextColor;
                    break;

                default:
                    statusText = FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Pending, language);
                    dotColor = theme.WarningColor;
                    break;
            }
        }

        private static string BuildExplanation(FeedbackSubmissionStatus record, string language)
        {
            if (record.State == FeedbackDeliveryState.Received)
                return record.PartialAttachments ? FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Partial, language) : string.Empty;

            // Stopped already displays its full explanation in the status line; avoid duplicating it verbatim.
            if (record.State == FeedbackDeliveryState.Stopped)
                return string.Empty;

            string explanation = string.IsNullOrEmpty(record.FailureCode)
                ? FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Saved, language)
                : FailureHint(record.FailureCode, language);

            if (record.State == FeedbackDeliveryState.NeedsAction && !string.IsNullOrEmpty(record.FailureCode))
                explanation += " (" + record.FailureCode + ")";

            return explanation;
        }

        private static void BuildEmptyState(
            RectTransform parent,
            FeedbackUiTheme theme,
            TMP_FontAsset font,
            string language)
        {
            RectTransform box = CreateRect("EmptyState", parent);
            var layout = box.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(28, 28, 64, 64);
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            string text = FeedbackTextCatalog.ResolveDetail(
                FeedbackUploadQueue.StorageReadable ? FeedbackDetailTextId.Empty : FeedbackDetailTextId.RecordsUnavailable,
                language);
            TMP_Text label = CreateLabel(box, "EmptyText", text, font, 14.5f, theme.MutedTextColor, TextAlignmentOptions.Center);
            label.gameObject.AddComponent<LayoutElement>().minHeight = 24f;
        }

        private static void AddRow(
            MonoBehaviour coroutineHost,
            RectTransform parent,
            FeedbackUiConfiguration configuration,
            FeedbackUiTheme theme,
            TMP_FontAsset font,
            string language,
            string statusText,
            string dateText,
            string id,
            string explanation,
            bool retry,
            Color dotColor,
            bool showTopDivider,
            Dictionary<string, Button> copyButtons,
            Dictionary<string, Button> retryButtons,
            Action onRetryTriggered)
        {
            if (showTopDivider)
            {
                RectTransform divider = CreateRect("RowDivider", parent);
                var divImg = divider.gameObject.AddComponent<Image>();
                divImg.color = theme.BorderColor;
                divImg.raycastTarget = false;
                var divLe = divider.gameObject.AddComponent<LayoutElement>();
                divLe.minHeight = 1f;
                divLe.preferredHeight = 1f;
            }

            RectTransform row = CreateRect("Submission", parent);
            var rowLayout = row.gameObject.AddComponent<VerticalLayoutGroup>();
            rowLayout.padding = new RectOffset(28, 28, 20, 20);
            rowLayout.spacing = 8f;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = false;

            // Line 1: quiet 7px status dot + crisp status text (left) | muted timestamp (right)
            RectTransform headerRow = CreateRect("HeaderRow", row);
            var headerLayout = headerRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            headerLayout.spacing = 10f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;
            headerRow.gameObject.AddComponent<LayoutElement>().minHeight = 22f;

            RectTransform dotRect = CreateRect("StatusDot", headerRow);
            var dotImg = dotRect.gameObject.AddComponent<Image>();
            dotImg.sprite = FeedbackVisualResources.CircleDot;
            dotImg.color = dotColor;
            dotImg.raycastTarget = false;
            var dotLe = dotRect.gameObject.AddComponent<LayoutElement>();
            dotLe.minWidth = 7f;
            dotLe.preferredWidth = 7f;
            dotLe.minHeight = 7f;
            dotLe.preferredHeight = 7f;

            TMP_Text statusLabel = CreateLabel(headerRow, "StatusText", statusText, font, 15f, theme.TextColor, TextAlignmentOptions.MidlineLeft);
            statusLabel.textWrappingMode = TextWrappingModes.NoWrap;
            statusLabel.overflowMode = TextOverflowModes.Ellipsis;
            statusLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            if (!string.IsNullOrEmpty(dateText))
            {
                TMP_Text dateLabel = CreateLabel(headerRow, "Date", dateText, font, 13f, theme.MutedTextColor, TextAlignmentOptions.MidlineRight);
                dateLabel.textWrappingMode = TextWrappingModes.NoWrap;
            }

            if (!string.IsNullOrEmpty(explanation))
            {
                RectTransform expWrap = CreateRect("ExplanationRow", row);
                var expLayout = expWrap.gameObject.AddComponent<HorizontalLayoutGroup>();
                expLayout.padding = new RectOffset(17, 0, 0, 0);
                expLayout.childControlWidth = true;
                expLayout.childControlHeight = true;
                expLayout.childForceExpandWidth = true;
                expLayout.childForceExpandHeight = false;
                expWrap.gameObject.AddComponent<LayoutElement>().minHeight = 20f;

                TMP_Text expLabel = CreateLabel(expWrap, "Explanation", explanation, font, 13.5f, theme.MutedTextColor, TextAlignmentOptions.TopLeft);
                expLabel.gameObject.AddComponent<LayoutElement>().minHeight = 18f;
            }

            if (string.IsNullOrEmpty(id))
                return;

            // MetaRow contains BOTH bare SubmissionId and direct child Actions
            // so retry.transform.parent.parent resolves directly to MetaRow containing id.
            RectTransform metaRow = CreateRect("MetaRow", row);
            var metaLayout = metaRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            metaLayout.padding = new RectOffset(17, 0, 2, 0);
            metaLayout.spacing = 12f;
            metaLayout.childAlignment = TextAnchor.MiddleLeft;
            metaLayout.childControlWidth = true;
            metaLayout.childControlHeight = true;
            metaLayout.childForceExpandWidth = false;
            metaLayout.childForceExpandHeight = false;
            metaRow.gameObject.AddComponent<LayoutElement>().minHeight = 32f;

            TMP_Text idLabel = CreateLabel(metaRow, "SubmissionId", id, font, 13f, theme.MutedTextColor, TextAlignmentOptions.MidlineLeft);
            idLabel.characterSpacing = 0.6f;
            idLabel.textWrappingMode = TextWrappingModes.NoWrap;
            idLabel.overflowMode = TextOverflowModes.Ellipsis;
            idLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            RectTransform actions = CreateRect("Actions", metaRow);
            var actionsLayout = actions.gameObject.AddComponent<HorizontalLayoutGroup>();
            actionsLayout.spacing = 8f;
            actionsLayout.childAlignment = TextAnchor.MiddleRight;
            actionsLayout.childControlWidth = true;
            actionsLayout.childControlHeight = true;
            actionsLayout.childForceExpandWidth = false;
            actionsLayout.childForceExpandHeight = false;

            string copyDefaultLabel = FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.CopyNumber, language);
            string copiedLabel = FeedbackTextCatalog.ResolveUi(FeedbackUiTextId.Copied, language);
            Button copy = CreateOutlineActionButton(
                actions,
                "CopyButton",
                copyDefaultLabel,
                theme.SecondaryColor,
                theme.MutedTextColor,
                theme.BorderColor,
                font,
                out TMP_Text copyText,
                out Image copyBorder);

            copy.onClick.AddListener(() =>
            {
                GUIUtility.systemCopyBuffer = id;
                FeedbackPanel.SafeInvokeSound(configuration, FeedbackSoundEvent.Copy);
                if (coroutineHost != null && coroutineHost.isActiveAndEnabled && Application.isPlaying)
                {
                    coroutineHost.StartCoroutine(FlashCopiedFeedback(
                        copyText,
                        copyBorder,
                        copyDefaultLabel,
                        copiedLabel,
                        theme.BorderColor,
                        theme.FocusBorderColor));
                }
            });
            if (copyButtons != null)
                copyButtons[id] = copy;

            if (retry)
            {
                Button retryBtn = CreateOutlineActionButton(
                    actions,
                    "RetryButton",
                    FeedbackTextCatalog.ResolveDetail(FeedbackDetailTextId.Retry, language),
                    theme.SecondaryColor,
                    theme.TextColor,
                    theme.BorderColor,
                    font,
                    out _,
                    out _);

                retryBtn.onClick.AddListener(() =>
                {
                    FeedbackPanel.SafeInvokeSound(configuration, FeedbackSoundEvent.Click);
                    bool started = FeedbackSubmissionService.RetrySubmission(id);
                    if (!started)
                        onRetryTriggered?.Invoke();
                });
                retryBtn.interactable = !FeedbackUploadQueue.IsProcessing;
                if (retryButtons != null)
                    retryButtons[id] = retryBtn;
            }
        }

        private static IEnumerator FlashCopiedFeedback(
            TMP_Text label,
            Image border,
            string defaultText,
            string copiedText,
            Color defaultBorder,
            Color highlightBorder)
        {
            if (label != null)
                label.text = copiedText;
            if (border != null)
                border.color = highlightBorder;

            float elapsed = 0f;
            while (elapsed < 1.3f)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            if (label != null)
                label.text = defaultText;
            if (border != null)
                border.color = defaultBorder;
        }

        private static Button CreateOutlineActionButton(
            RectTransform parent,
            string name,
            string labelText,
            Color fillColor,
            Color textColor,
            Color borderColor,
            TMP_FontAsset font,
            out TMP_Text label,
            out Image borderImage)
        {
            RectTransform rect = CreateRect(name, parent);
            var bg = rect.gameObject.AddComponent<Image>();
            bg.sprite = FeedbackVisualResources.RoundedFill4;
            bg.type = Image.Type.Sliced;
            bg.color = Color.white;

            borderImage = AddBorderOverlay(rect, FeedbackVisualResources.RoundedBorder4, borderColor);

            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            FeedbackVisualResources.ApplyButtonColors(button, fillColor);
            button.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            var hLayout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            hLayout.padding = new RectOffset(12, 12, 5, 5);
            hLayout.childAlignment = TextAnchor.MiddleCenter;
            hLayout.childControlWidth = true;
            hLayout.childControlHeight = true;
            hLayout.childForceExpandWidth = false;
            hLayout.childForceExpandHeight = false;

            var le = rect.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 30f;
            le.preferredHeight = 30f;
            le.flexibleWidth = 0f;

            label = CreateLabel(rect, "Label", labelText, font, 12.5f, textColor, TextAlignmentOptions.Center);
            label.textWrappingMode = TextWrappingModes.NoWrap;
            return button;
        }

        internal static Image AddBorderOverlay(RectTransform parent, Sprite borderSprite, Color borderColor)
        {
            RectTransform borderRect = CreateRect("Border", parent);
            borderRect.anchorMin = Vector2.zero;
            borderRect.anchorMax = Vector2.one;
            borderRect.offsetMin = Vector2.zero;
            borderRect.offsetMax = Vector2.zero;

            var border = borderRect.gameObject.AddComponent<Image>();
            border.sprite = borderSprite;
            border.type = Image.Type.Sliced;
            border.color = borderColor;
            border.raycastTarget = false;

            var le = borderRect.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            return border;
        }

        internal static TMP_Text CreateLabel(
            Transform parent,
            string name,
            string text,
            TMP_FontAsset font,
            float size,
            Color color,
            TextAlignmentOptions alignment)
        {
            RectTransform rect = CreateRect(name, parent);
            var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null)
                label.font = font;
            label.fontSize = size;
            label.color = color;
            label.richText = false;
            label.raycastTarget = false;
            label.alignment = alignment;
            label.textWrappingMode = TextWrappingModes.Normal;
            label.text = text;
            return label;
        }

        internal static RectTransform CreateRect(string name, Transform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }
    }

    /// <summary>Small read-only receipt view; retries always address the original submission.</summary>
    public sealed class FeedbackSubmissionHistoryView : MonoBehaviour
    {
        private const float DefaultWidth = 720f;
        private const float DefaultHeight = 642f;

        private FeedbackUiConfiguration configuration;
        private FeedbackUiTheme theme;
        private bool ownsTheme;
        private RectTransform safeArea;
        private RectTransform panel;
        private RectTransform content;
        private FeedbackSubmissionResult? localFailure;
        private readonly Dictionary<string, Button> retryButtons = new();
        private readonly Dictionary<string, Button> copyButtons = new();
        private Button closeButton;
        private ScrollRect scroll;
        private Action close;
        private EventSystem eventSystem;
        private GameObject previousSelection;
        private Rect lastSafeArea;
        private Vector2 lastParentSize;

        private string Language => configuration.LanguageCodeResolver?.Invoke() ?? CultureInfo.CurrentUICulture.Name;
        private string Text(FeedbackDetailTextId id) => FeedbackTextCatalog.ResolveDetail(id, Language);

        internal static FeedbackSubmissionHistoryView Create(
            RectTransform parent,
            FeedbackUiConfiguration configuration,
            FeedbackSubmissionResult? localFailure,
            Action close)
        {
            RectTransform root = Rect("FeedbackSubmissionDetails", parent);
            Stretch(root);
            var canvasGroup = root.gameObject.AddComponent<CanvasGroup>();
            var overlay = root.gameObject.AddComponent<Image>();
            overlay.color = configuration?.Theme != null
                ? configuration.Theme.OverlayColor
                : new Color(0.055f, 0.055f, 0.063f, 0.80f);
            overlay.raycastTarget = true;

            var view = root.gameObject.AddComponent<FeedbackSubmissionHistoryView>();
            view.configuration = configuration ?? new FeedbackUiConfiguration();
            view.theme = view.configuration.Theme != null ? view.configuration.Theme : FeedbackUiTheme.CreateRuntimeDefault();
            view.ownsTheme = view.configuration.Theme == null;
            view.localFailure = localFailure;
            view.close = close;
            view.eventSystem = EventSystem.current;
            view.previousSelection = view.eventSystem != null ? view.eventSystem.currentSelectedGameObject : null;
            view.Build(canvasGroup);
            view.Refresh();
            FeedbackSubmissionService.StatusChanged += view.OnStatusChanged;
            return view;
        }

        private void Build(CanvasGroup rootGroup)
        {
            TMP_FontAsset font = FeedbackVisualResources.ResolveFont(theme, Language);

            safeArea = Rect("SafeArea", (RectTransform)transform);
            Stretch(safeArea);

            panel = Rect("Panel", safeArea);
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f);
            panel.sizeDelta = new Vector2(DefaultWidth, DefaultHeight);

            var panelBg = panel.gameObject.AddComponent<Image>();
            panelBg.sprite = theme.PanelSprite != null ? theme.PanelSprite : FeedbackVisualResources.RoundedFill4;
            panelBg.type = Image.Type.Sliced;
            panelBg.color = theme.PanelColor;

            RectTransform heading = Rect("Heading", panel);
            heading.anchorMin = new Vector2(0f, 1f);
            heading.anchorMax = Vector2.one;
            heading.pivot = new Vector2(0.5f, 1f);
            heading.offsetMin = new Vector2(28f, -64f);
            heading.offsetMax = new Vector2(-24f, 0f);
            var headerLayout = heading.gameObject.AddComponent<HorizontalLayoutGroup>();
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;

            TMP_Text titleLabel = FeedbackHistoryCardBuilder.CreateLabel(
                heading, "Title", Text(FeedbackDetailTextId.Recent), font, 20f, theme.TextColor, TextAlignmentOptions.MidlineLeft);
            titleLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            AddDivider(panel, -64f, isTopAnchored: true);

            // Keeps UnityEngine.UI.Mask on Viewport for existing PlayMode contract compatibility
            RectTransform scrollRoot = Rect("ScrollView", panel);
            Stretch(scrollRoot);
            scrollRoot.offsetMin = new Vector2(0f, 65f);
            scrollRoot.offsetMax = new Vector2(0f, -65f);
            scroll = scrollRoot.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.scrollSensitivity = 32f;
            scroll.movementType = ScrollRect.MovementType.Clamped;

            RectTransform viewport = Rect("Viewport", scrollRoot);
            Stretch(viewport);
            var maskImg = viewport.gameObject.AddComponent<Image>();
            maskImg.color = Color.white;
            var mask = viewport.gameObject.AddComponent<Mask>();
            mask.showMaskGraphic = false;

            content = Rect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = Vector2.zero;
            var contentLayout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            contentLayout.spacing = 0f;
            contentLayout.childForceExpandHeight = false;
            contentLayout.childControlHeight = true;
            contentLayout.childControlWidth = true;
            contentLayout.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = viewport;
            scroll.content = content;

            AddDivider(panel, 64f, isTopAnchored: false);

            RectTransform footer = Rect("Footer", panel);
            footer.anchorMin = Vector2.zero;
            footer.anchorMax = new Vector2(1f, 0f);
            footer.pivot = new Vector2(0.5f, 0f);
            footer.offsetMin = new Vector2(28f, 0f);
            footer.offsetMax = new Vector2(-28f, 64f);

            RectTransform closeRect = Rect("CloseButton", footer);
            closeRect.anchorMin = new Vector2(1f, 0.5f);
            closeRect.anchorMax = new Vector2(1f, 0.5f);
            closeRect.pivot = new Vector2(1f, 0.5f);
            closeRect.sizeDelta = new Vector2(86f, 36f);
            closeRect.anchoredPosition = Vector2.zero;

            var closeImg = closeRect.gameObject.AddComponent<Image>();
            closeImg.sprite = theme.ButtonSprite != null ? theme.ButtonSprite : FeedbackVisualResources.RoundedFill4;
            closeImg.type = Image.Type.Sliced;
            closeImg.color = Color.white;
            FeedbackHistoryCardBuilder.AddBorderOverlay(closeRect, FeedbackVisualResources.RoundedBorder4, theme.BorderColor);

            closeButton = closeRect.gameObject.AddComponent<Button>();
            closeButton.targetGraphic = closeImg;
            FeedbackVisualResources.ApplyButtonColors(closeButton, theme.SecondaryColor);
            closeButton.navigation = new Navigation { mode = Navigation.Mode.Automatic };

            TMP_Text closeLabel = FeedbackHistoryCardBuilder.CreateLabel(
                closeRect, "Label", Text(FeedbackDetailTextId.Close), font, 13.5f, theme.TextColor, TextAlignmentOptions.Center);
            Stretch(closeLabel.rectTransform);
            closeButton.onClick.AddListener(() => close?.Invoke());

            FeedbackHistoryCardBuilder.AddBorderOverlay(panel, FeedbackVisualResources.RoundedBorder4, theme.BorderColor);

            ApplySafeArea();

            var animator = gameObject.AddComponent<FeedbackPanelAnimator>();
            animator.Configure(rootGroup, panel);
            animator.PlayEnter();

            if (eventSystem != null)
                eventSystem.SetSelectedGameObject(closeButton.gameObject);
        }

        private void ApplySafeArea()
        {
            if (safeArea == null || Screen.width <= 0 || Screen.height <= 0)
                return;

            lastSafeArea = Screen.safeArea;
            safeArea.anchorMin = new Vector2(lastSafeArea.xMin / Screen.width, lastSafeArea.yMin / Screen.height);
            safeArea.anchorMax = new Vector2(lastSafeArea.xMax / Screen.width, lastSafeArea.yMax / Screen.height);
            safeArea.offsetMin = safeArea.offsetMax = Vector2.zero;

            var parentRect = safeArea.parent as RectTransform;
            Vector2 available = safeArea.rect.size;
            if (available.x <= 1f || available.y <= 1f)
            {
                available = parentRect != null && parentRect.rect.width > 1f
                    ? new Vector2(parentRect.rect.width * (lastSafeArea.width / Screen.width),
                                  parentRect.rect.height * (lastSafeArea.height / Screen.height))
                    : new Vector2(1920f * (lastSafeArea.width / Screen.width), 1080f * (lastSafeArea.height / Screen.height));
            }
            lastParentSize = available;

            if (panel != null && available.x > 64f && available.y > 64f)
            {
                panel.sizeDelta = new Vector2(
                    Mathf.Min(DefaultWidth, available.x - 32f),
                    Mathf.Min(DefaultHeight, available.y - 32f));
            }
        }

        private void AddDivider(RectTransform parentPanel, float yOffset, bool isTopAnchored)
        {
            RectTransform line = Rect("Divider", parentPanel);
            line.anchorMin = new Vector2(0f, isTopAnchored ? 1f : 0f);
            line.anchorMax = new Vector2(1f, isTopAnchored ? 1f : 0f);
            line.offsetMin = new Vector2(0f, isTopAnchored ? yOffset - 1f : yOffset);
            line.offsetMax = new Vector2(0f, isTopAnchored ? yOffset : yOffset + 1f);
            var img = line.gameObject.AddComponent<Image>();
            img.color = theme.BorderColor;
            img.raycastTarget = false;
        }

        private void OnStatusChanged(FeedbackSubmissionStatus _) => Refresh();

        private void Update()
        {
            if (lastSafeArea != Screen.safeArea ||
                (safeArea != null && safeArea.rect.width > 1f && Vector2.SqrMagnitude(safeArea.rect.size - lastParentSize) > 4f))
            {
                ApplySafeArea();
            }

            foreach (Button button in retryButtons.Values)
            {
                if (button != null)
                    button.interactable = !FeedbackUploadQueue.IsProcessing;
            }

            if (FeedbackShortcutInput.TryConsumeEscape())
                close?.Invoke();
        }

        public void Refresh()
        {
            if (content == null)
                return;

            GameObject selected = eventSystem != null ? eventSystem.currentSelectedGameObject : null;
            string selectedId = null;
            bool selectedRetry = false;
            foreach (var entry in copyButtons)
            {
                if (entry.Value != null && entry.Value.gameObject == selected)
                    selectedId = entry.Key;
            }
            foreach (var entry in retryButtons)
            {
                if (entry.Value != null && entry.Value.gameObject == selected)
                {
                    selectedId = entry.Key;
                    selectedRetry = true;
                }
            }

            bool hasExistingRows = content.childCount > 0;
            float scrollPosition = hasExistingRows && scroll != null ? scroll.verticalNormalizedPosition : 1f;
            retryButtons.Clear();
            copyButtons.Clear();

            for (int i = content.childCount - 1; i >= 0; i--)
            {
                GameObject child = content.GetChild(i).gameObject;
                child.SetActive(false);
                if (Application.isPlaying)
                    Destroy(child);
                else
                    DestroyImmediate(child);
            }

            FeedbackHistoryCardBuilder.Populate(
                this,
                content,
                configuration,
                theme,
                Language,
                localFailure,
                copyButtons,
                retryButtons,
                Refresh);

            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            if (scroll != null)
                scroll.verticalNormalizedPosition = scrollPosition;

            if (selectedId != null && eventSystem != null)
            {
                Button target = null;
                if (selectedRetry)
                    retryButtons.TryGetValue(selectedId, out target);
                if (target == null || !target.IsInteractable())
                    copyButtons.TryGetValue(selectedId, out target);
                eventSystem.SetSelectedGameObject(target != null ? target.gameObject : closeButton.gameObject);
            }
        }

        private static RectTransform Rect(string name, RectTransform parent)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        internal void ReleaseSelection()
        {
            if (eventSystem != null && eventSystem.currentSelectedGameObject != null &&
                eventSystem.currentSelectedGameObject.transform.IsChildOf(transform))
            {
                eventSystem.SetSelectedGameObject(previousSelection != null && previousSelection.activeInHierarchy
                    ? previousSelection : null);
            }
        }

        private void OnDestroy()
        {
            FeedbackSubmissionService.StatusChanged -= OnStatusChanged;
            ReleaseSelection();
            if (ownsTheme && theme != null)
            {
                if (Application.isPlaying) Destroy(theme);
                else DestroyImmediate(theme);
            }
        }
    }
}
