using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Console.Security;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    public sealed partial class NativeConsole
    {
        private static readonly Color PanelBorderColor = new Color(.74f, .79f, .90f, .28f);
        private static readonly Color PanelFillColor = new Color(.036f, .040f, .054f, .85f);
        private static readonly Color PanelFallbackFillColor = new Color(.044f, .048f, .064f, .92f);
        private static readonly Color TopSheenColor = new Color(1f, 1f, 1f, .07f);
        private static readonly Color DividerColor = new Color(.72f, .77f, .88f, .15f);
        private static readonly Color SurfaceColor = new Color(.15f, .17f, .23f, .62f);
        private static readonly Color ActivePillColor = new Color(.26f, .31f, .44f, .78f);
        private static readonly Color InputSurfaceColor = new Color(.022f, .026f, .036f, .68f);
        private static readonly Color GhostButtonColor = new Color(0f, 0f, 0f, 0f);
        private static readonly Color SelectedColor = new Color(.330f, .380f, .860f, .92f);
        private static readonly Color AccentColor = new Color(.615f, .670f, .990f);
        private static readonly Color TextColor = new Color(.960f, .966f, .984f);
        private static readonly Color MutedColor = new Color(.600f, .635f, .710f);
        private static readonly Color HeaderScrimColor = new Color(.030f, .034f, .046f, .88f);
        private static readonly Color GhostTextColor = new Color(.600f, .635f, .710f, .48f);
        private RectTransform panel;
        private ConsoleSurface panelBackdrop, panelGlassTint;
        private ConsoleBackdropBlur backdropBlur;
        private bool backdropRefreshPending;
        private Text completionCaption, fontSizeLabel, emptyOutput, keyboardHint, titleBadge, promptLabel, ghostText;
        private Button clearButton, copyButton, fontSmallerButton, fontLargerButton;
        private Button runButton, cancelButton, followButton, maximizeButton;
        private Button pinButton, filterButton;
        private RectTransform modeSwitcherRoot;
        private Button modeTerminalButton, modeQuickButton, modeCommandsButton;
        private Text filterButtonLabel, statusToastLabel;
        private RectTransform pinnedBar, pinnedContent, statusToast, resizeGrip;
        private List<Button> pinnedChipButtons;
        private ConsoleIcon stateIcon, cancelIcon, followIcon, pinIcon, maximizeIcon;
        private ConsoleActionHint stateHint, followHint, pinHint, filterHint, maximizeHint;
        private bool compactToolbar;
        private bool compactVertical;
        private bool pinnedBarVisible;
        private bool searchRowYielded;
        private bool lastTitleBadgeInitialized;
        private bool lastTitleBadgeVisible;
        private bool lastTitleBadgeNarrow;
        private string lastTitleBadgeText = string.Empty;
        private Color lastTitleBadgeColor;
        private bool chromeLayoutInitialized;
        private float lastChromeWidth;
        private float lastChromeHeight;
        private ConsoleViewMode lastChromeViewMode;
        private bool lastChromeSearchVisible;
        private bool lastChromeSearchRowYielded;
        private bool lastChromeHasSearchRow;
        internal float? TestKeyboardHeightOverride;
        private RectTransform actionHint, actionHintTarget;
        private Text actionHintLabel;
        private Vector3[] hintCorners;
        private bool followOutput = true;
        private RectTransform searchRow;
        private ConsoleInputField logSearch;
        private ConsoleInputField rowSelectInput;
        private RectTransform rowSelectOverlay;
        private UnityEngine.UI.Button searchButton, clearSearchButton;
        private ConsoleActionHint copyHint;
        private string outputQuery = string.Empty;
        private bool searchVisible;
        private bool usingTouchLayout;
        private bool usingLandscapeLayout;
        private Canvas viewCanvas;
        private CanvasScaler viewScaler;
        private ConsoleCommandHintView commandHint;
        private RectTransform completionList;
        private const int MaximumCompletionRows = 8;
        private RectTransform confirmationRow;
        private Text confirmationMessage;
        private Button confirmButton;
        private const float ConfirmationHeight = 46;
        private float PinnedBarOffset => pinnedBarVisible ? 36f : 0f;
        private float HintHeight => shownPrompt != null ? ConfirmationHeight + 6
            : commandHint != null && commandHint.IsVisible ? commandHint.Height + 6 : 0;

        private void EnsureView()
        {
            RefreshFont();
            if (view) return;
            outputRows = new List<Text>();
            outputRowInteractables = new List<ConsoleOutputRowInteractable>();
            completionRows = new List<Button>();
            completionTicks = new List<Image>();
            completionDescriptions = new List<Text>();
            completionSignatures = new List<Text>();
            pinnedChipButtons = new List<Button>();
            view = new GameObject("ZE Console", typeof(RectTransform));
            view.SetActive(false);
            view.transform.SetParent(transform, false);
            var canvas = view.AddComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 30000;
            var scaler = view.AddComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            view.AddComponent<GraphicRaycaster>();
            viewCanvas = canvas; viewScaler = scaler;
            scaler.referenceResolution = new Vector2(1280, 720); scaler.matchWidthOrHeight = .5f;

            panel = Rect("Panel", view.transform);
            panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.zero;
            panel.anchoredPosition = hasCustomPosition ? customPosition : defaultPosition;
            BuildPanelChrome();

            var terminal = Icon("Terminal", panel, ConsoleGlyph.Terminal);
            terminal.color = AccentColor;
            Stretch(terminal.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(16, -31), new Vector2(34, -13));
            var title = Chrome("Title", panel, "ZE Console", 13); title.fontStyle = FontStyle.Bold;
            Stretch(title.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(40, -36), new Vector2(124, -8));

            BuildModeSwitcher();

            titleBadge = Chrome("TitleBadge", panel, string.Empty, 11);
            titleBadge.color = AccentColor;
            Stretch(titleBadge.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(314, -36), new Vector2(410, -8));
            titleBadge.gameObject.SetActive(false);

            statusToast = Rect("StatusToast", panel);
            Stretch(statusToast, new Vector2(0, 1), new Vector2(1, 1), new Vector2(314, -34), new Vector2(-114, -10));
            statusToastLabel = Chrome("ToastText", statusToast, string.Empty, 12);
            statusToastLabel.alignment = TextAnchor.MiddleRight;
            statusToastLabel.color = new Color(.45f, .86f, .65f);
            Stretch(statusToastLabel.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            statusToast.gameObject.SetActive(false);

            stateIcon = Icon("Status", panel, ConsoleGlyph.Ready); stateIcon.raycastTarget = true;
            Stretch(stateIcon.rectTransform, Vector2.one, Vector2.one, new Vector2(-98, -30), new Vector2(-82, -14));
            stateHint = Hint(stateIcon.gameObject, "就绪");
            maximizeButton = MakeGhostIconButton(panel, "最大化", ConsoleGlyph.Maximize, "最大化控制台", Vector2.one, new Vector2(-74, -36), new Vector2(-46, -8), ToggleMaximized);
            maximizeIcon = maximizeButton.GetComponentInChildren<ConsoleIcon>();
            maximizeHint = maximizeButton.GetComponent<ConsoleActionHint>();
            MakeGhostIconButton(panel, "关闭", ConsoleGlyph.Close, "关闭控制台 · Esc", Vector2.one, new Vector2(-40, -36), new Vector2(-12, -8), Close);

            BuildTerminalToolbar();
            BuildTerminalOutputArea();
            BuildTerminalInputArea();
            BuildResizeGrip();

            RefreshMaximizeButton();
            RebuildPinnedChips();
            RefreshPinButton();
            UpdateCopyHintMessage();
        }

        private void BuildPanelChrome()
        {
            panelBackdrop = Surface(panel, GhostButtonColor, 8);
            var tintRect = Rect("GlassTint", panel);
            Stretch(tintRect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            panelGlassTint = Surface(tintRect, PanelFallbackFillColor, 8);
            panelGlassTint.BorderWidth = 1f;
            panelGlassTint.BorderColor = PanelBorderColor;
            panelGlassTint.raycastTarget = false;
            var headerScrim = Rect("HeaderScrim", panel);
            Stretch(headerScrim, new Vector2(0, 1), Vector2.one, new Vector2(1, -44), new Vector2(-1, -1));
            Surface(headerScrim, HeaderScrimColor, 7).raycastTarget = false;
            var headerScrimBase = Rect("HeaderScrimBase", headerScrim);
            Stretch(headerScrimBase, Vector2.zero, new Vector2(1, 0), Vector2.zero, new Vector2(0, 8));
            var headerScrimBaseImg = headerScrimBase.gameObject.AddComponent<Image>();
            headerScrimBaseImg.color = HeaderScrimColor;
            headerScrimBaseImg.raycastTarget = false;
            var topSheen = Rect("TopSheen", panel);
            Stretch(topSheen, new Vector2(0, 1), Vector2.one, new Vector2(6, -2), new Vector2(-6, -1));
            var topSheenImg = topSheen.gameObject.AddComponent<Image>();
            topSheenImg.color = TopSheenColor;
            topSheenImg.raycastTarget = false;
            var headerDivider = Rect("HeaderDivider", panel);
            Stretch(headerDivider, new Vector2(0, 1), Vector2.one, new Vector2(1, -44), new Vector2(-1, -43));
            var headerDivImg = headerDivider.gameObject.AddComponent<Image>(); headerDivImg.color = DividerColor; headerDivImg.raycastTarget = false;

            var headerDrag = Rect("HeaderDrag", panel);
            Stretch(headerDrag, new Vector2(0, 1), Vector2.one, new Vector2(0, -43), new Vector2(-118, 0));
            headerDrag.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0);
            var dragHandle = headerDrag.gameObject.AddComponent<ConsolePanelDragHandle>();
            dragHandle.CanvasRect = (RectTransform)view.transform;
            dragHandle.Dragged = OnPanelDragged;
            dragHandle.DragEnded = SavePreferences;
            dragHandle.DoubleClicked = ToggleMaximized;
            Hint(headerDrag.gameObject, "拖动移动窗口 · 双击最大化/还原");
        }

        private void BuildTerminalToolbar()
        {
            clearButton = MakeGhostIconButton(panel, "清空", ConsoleGlyph.Clear, "清空日志", new Vector2(0, 1), new Vector2(14, -76), new Vector2(44, -48), () => host.Session.ClearOutput());
            copyButton = MakeGhostIconButton(panel, "复制", ConsoleGlyph.Copy, "复制全部日志", new Vector2(0, 1), new Vector2(48, -76), new Vector2(78, -48), CopyOutput);
            copyHint = copyButton.GetComponent<ConsoleActionHint>();
            fontSmallerButton = MakeGhostIconButton(panel, "字号减小", ConsoleGlyph.FontSmaller, "减小字号", new Vector2(0, 1), new Vector2(92, -76), new Vector2(122, -48), () => ChangeFontSize(-2));
            fontLargerButton = MakeGhostIconButton(panel, "字号增大", ConsoleGlyph.FontLarger, "增大字号", new Vector2(0, 1), new Vector2(126, -76), new Vector2(156, -48), () => ChangeFontSize(2));
            fontSizeLabel = Chrome("FontSize", panel, fontSize.ToString(), 11);
            fontSizeLabel.color = MutedColor;
            Stretch(fontSizeLabel.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(162, -74), new Vector2(188, -50));
            searchButton = MakeGhostIconButton(panel, "搜索日志", ConsoleGlyph.Search, "搜索日志", new Vector2(0, 1), new Vector2(194, -76), new Vector2(224, -48), ToggleLogSearch);
            pinButton = MakeGhostIconButton(panel, "收藏", ConsoleGlyph.Pin, "收藏当前或最近命令", new Vector2(0, 1), new Vector2(228, -76), new Vector2(258, -48), TogglePinActiveCommand);
            pinIcon = pinButton.GetComponentInChildren<ConsoleIcon>();
            pinHint = pinButton.GetComponent<ConsoleActionHint>();
            filterButton = MakeButton(panel, "日志级别", "全部", new Vector2(0, 1), new Vector2(268, -75), new Vector2(368, -49), CycleOutputLevelFilter, 11);
            filterButton.targetGraphic.color = SurfaceColor;
            filterButtonLabel = filterButton.GetComponentInChildren<Text>(true);
            filterHint = Hint(filterButton.gameObject, "日志级别：全部 · 点击切换");
            RefreshFilterButton();
            followButton = MakeGhostIconButton(panel, "跟随", ConsoleGlyph.Follow, "自动跟随新日志：开 · 点击暂停", new Vector2(1, 1), new Vector2(-44, -76), new Vector2(-14, -48), ToggleFollow);
            followIcon = followButton.GetComponentInChildren<ConsoleIcon>();
            followHint = followButton.GetComponent<ConsoleActionHint>();
            RefreshFollowButton();
        }

        private Button MakeGhostIconButton(Transform parent, string name, ConsoleGlyph glyph, string hint, Vector2 anchor, Vector2 min, Vector2 max, Action action)
        {
            var button = MakeIconButton(parent, name, glyph, hint, anchor, min, max, action);
            ApplyFlatButtonTint(button, GhostButtonColor, new Color(.16f, .17f, .21f, .88f), new Color(.13f, .14f, .18f, .94f));
            return button;
        }

        private static void ApplyFlatButtonTint(Button button, Color normal, Color hover, Color pressed)
        {
            if (!button || !button.targetGraphic) return;
            button.targetGraphic.color = Color.white;
            var colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.selectedColor = normal;
            colors.pressedColor = pressed;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, normal.a * 0.5f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = .08f;
            button.colors = colors;
        }

        private void BuildTerminalOutputArea()
        {
            pinnedBar = Rect("PinnedBar", panel);
            Stretch(pinnedBar, new Vector2(0, 1), Vector2.one, new Vector2(12, -112), new Vector2(-12, -82));
            var pinnedScroll = pinnedBar.gameObject.AddComponent<ScrollRect>();
            pinnedScroll.horizontal = true; pinnedScroll.vertical = false;
            pinnedScroll.movementType = ScrollRect.MovementType.Clamped; pinnedScroll.scrollSensitivity = 20f;
            var pinnedViewport = Rect("Viewport", pinnedBar);
            Stretch(pinnedViewport, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            pinnedViewport.gameObject.AddComponent<RectMask2D>();
            pinnedViewport.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0);
            pinnedContent = Rect("Content", pinnedViewport);
            pinnedContent.anchorMin = new Vector2(0, 0); pinnedContent.anchorMax = new Vector2(0, 1); pinnedContent.pivot = new Vector2(0, 0.5f);
            pinnedContent.anchoredPosition = Vector2.zero; pinnedContent.sizeDelta = Vector2.zero;
            pinnedScroll.viewport = pinnedViewport; pinnedScroll.content = pinnedContent;
            pinnedBar.gameObject.SetActive(false);

            var scrollRoot = Rect("Output", panel); Stretch(scrollRoot, Vector2.zero, Vector2.one, new Vector2(12, 90), new Vector2(-12, -86));
            scroll = scrollRoot.gameObject.AddComponent<ScrollRect>(); scroll.horizontal = false; scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.onValueChanged.AddListener(_ => DismissRowTextSelection());
            var viewport = Rect("Viewport", scrollRoot); Stretch(viewport, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-10, 0));
            Surface(viewport, new Color(.020f, .024f, .034f, .56f), 5);
            viewport.gameObject.AddComponent<RectMask2D>();
            emptyOutput = Chrome("EmptyOutput", viewport, "ze-help", 14);
            emptyOutput.alignment = TextAnchor.MiddleCenter; emptyOutput.color = MutedColor;
            Stretch(emptyOutput.rectTransform, Vector2.zero, Vector2.one, new Vector2(16, 12), new Vector2(-16, -12));
            outputContent = Rect("Content", viewport); Stretch(outputContent, new Vector2(0, 1), Vector2.one, Vector2.zero, Vector2.zero); outputContent.pivot = new Vector2(.5f, 1);
            var layout = outputContent.gameObject.AddComponent<VerticalLayoutGroup>(); layout.spacing = 7; layout.padding = new RectOffset(14, 14, 12, 12);
            layout.childControlHeight = layout.childControlWidth = true; layout.childForceExpandHeight = false;
            outputContent.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = viewport; scroll.content = outputContent;
            var track = Rect("Scrollbar", scrollRoot); Stretch(track, new Vector2(1, 0), Vector2.one, new Vector2(-4, 2), new Vector2(-1, -2));
            track.gameObject.AddComponent<Image>().color = new Color(.12f, .13f, .15f, .35f);
            var handle = Rect("Handle", track); Stretch(handle, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var handleImage = handle.gameObject.AddComponent<Image>(); handleImage.color = new Color(.26f, .28f, .33f, .86f);
            var scrollbar = track.gameObject.AddComponent<Scrollbar>(); scrollbar.handleRect = handle; scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop; scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };
            scroll.verticalScrollbar = scrollbar; scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            if (searchVisible) ApplyLogSearchVisibility(true);
        }

        private void BuildTerminalInputArea()
        {
            promptLabel = Chrome("Prompt", panel, ">", 18); promptLabel.color = AccentColor;
            Stretch(promptLabel.rectTransform, Vector2.zero, Vector2.zero, new Vector2(12, 36), new Vector2(30, 74));
            input = MakeInput(panel, "Input", "ze-help", fontSize, ConsoleLexer.MaximumLineLength);
            input.ShouldSwallowKeyEvent = ShouldSwallowCommandInputEvent;
            input.KeepActiveOnSubmit = true;
            Stretch(input.GetComponent<RectTransform>(), Vector2.zero, new Vector2(1, 0), new Vector2(34, 36), new Vector2(-104, 74));
            var ghostClip = Rect("GhostClip", input.transform);
            Stretch(ghostClip, Vector2.zero, Vector2.one, new Vector2(10, 3), new Vector2(-10, -3));
            ghostClip.gameObject.AddComponent<RectMask2D>();
            ghostText = Text("GhostText", ghostClip, string.Empty);
            ghostText.fontSize = fontSize;
            ghostText.alignment = TextAnchor.MiddleLeft;
            ghostText.color = GhostTextColor;
            ghostText.supportRichText = true;
            ghostText.horizontalOverflow = HorizontalWrapMode.Overflow;
            ghostText.verticalOverflow = VerticalWrapMode.Truncate;
            Stretch(ghostText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            ghostText.gameObject.SetActive(false);
            input.onValueChanged.AddListener(InputChanged);
            input.onSubmit.AddListener(SubmitInput);
            if (retainedCaret >= 0)
            {
                input.SetTextWithoutNotify(retainedInput);
                restoreCaret = Mathf.Min(retainedCaret, retainedInput.Length);
                retainedInput = string.Empty;
                retainedCaret = -1;
                outputContent.anchoredPosition = retainedOutputPosition;
            }
            runButton = MakeIconButton(panel, "运行", ConsoleGlyph.Run, "执行命令 · Enter", new Vector2(1, 0), new Vector2(-94, 36), new Vector2(-56, 74), () => SubmitInput(input.text));
            runButton.targetGraphic.color = SelectedColor;
            cancelButton = MakeIconButton(panel, "取消", ConsoleGlyph.Stop, "取消当前执行", new Vector2(1, 0), new Vector2(-50, 36), new Vector2(-12, 74), () => host.Session.CancelCurrent());
            cancelIcon = cancelButton.GetComponentInChildren<ConsoleIcon>();
            RefreshActivityState();
            keyboardHint = Chrome("KeyboardHint", panel, "Tab/↑↓ 补全  ·  → 采纳  ·  Enter 执行  ·  Ctrl+F 搜索", 11);
            keyboardHint.color = MutedColor;
            Stretch(keyboardHint.rectTransform, Vector2.zero, new Vector2(1, 0), new Vector2(12, 8), new Vector2(-12, 30));
            keyboardHint.raycastTarget = true;
            Hint(keyboardHint.gameObject, "Tab/Shift+Tab 或 ↑↓ 循环填入候选 · → 采纳灰字补全 · Enter 直接执行 · Ctrl+Backspace 按词删 · Ctrl+F 搜索 · Ctrl+L 清屏 · Esc 关闭");

            commandHint = new ConsoleCommandHintView(panel, viewFont, fontSize);
            Stretch(commandHint.Root, Vector2.zero, new Vector2(1, 0), new Vector2(12, 84), new Vector2(-12, 84 + commandHint.Height));

            completions = Rect("Completions", panel); Stretch(completions, Vector2.zero, new Vector2(1, 0), new Vector2(12, 90), new Vector2(-12, 330));
            var compSurface = Surface(completions, new Color(.058f, .064f, .082f, 1f), 6);
            compSurface.BorderWidth = 1f;
            compSurface.BorderColor = PanelBorderColor;
            completionList = Rect("Choices", completions); Stretch(completionList, Vector2.zero, Vector2.one, new Vector2(6, 4), new Vector2(-6, -4));
            var completionLayout = completionList.gameObject.AddComponent<VerticalLayoutGroup>(); completionLayout.childControlHeight = completionLayout.childControlWidth = true; completionLayout.childForceExpandHeight = false;
            completions.gameObject.SetActive(false);
        }

        private void BuildResizeGrip()
        {
            resizeGrip = Rect("ResizeGrip", panel);
            Stretch(resizeGrip, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-20, 2), new Vector2(-2, 20));
            resizeGrip.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0);
            var resizeIcon = Icon("ResizeIcon", resizeGrip, ConsoleGlyph.Resize);
            resizeIcon.color = MutedColor;
            Stretch(resizeIcon.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var resizeHandle = resizeGrip.gameObject.AddComponent<ConsolePanelResizeHandle>();
            resizeHandle.CanvasRect = (RectTransform)view.transform;
            resizeHandle.Resized = OnPanelResized;
            resizeHandle.ResizeEnded = SavePreferences;
            Hint(resizeGrip.gameObject, "拖动调整窗口大小");
        }

        private void EnsureCompletionNavigation()
        {
            if (completionCaption) return;
            completionCaption = Chrome("CompletionCaption", completions, "");
            var header = completionCaption.rectTransform;
            Stretch(header, new Vector2(0, 1), Vector2.one, new Vector2(10, -30), new Vector2(-6, -2));
            MakeIconButton(header, "上一项", ConsoleGlyph.Up, "上一条补全", Vector2.one,
                new Vector2(-72, -26), new Vector2(-38, -2), () => NavigateCompletionByUser(-1));
            MakeIconButton(header, "下一项", ConsoleGlyph.Down, "下一条补全", Vector2.one,
                new Vector2(-34, -26), new Vector2(0, -2), () => NavigateCompletionByUser(1));
        }

        private void EnsureCompletionRows(int count)
        {
            while (completionRows.Count < count)
            {
                int index = completionRows.Count;
                var button = MakeButton(completionList, "Completion", "", Vector2.zero, Vector2.zero, Vector2.zero,
                    () => ApplyCompletion(completionOffset + index), fontSize);
                button.gameObject.AddComponent<RectMask2D>();
                var label = button.GetComponentInChildren<Text>(true);
                label.alignment = TextAnchor.MiddleLeft;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.supportRichText = true;
                Stretch(label.rectTransform, Vector2.zero, Vector2.one, new Vector2(12, 2), new Vector2(-10, -2));

                var tickRect = Rect("ActiveTick", button.transform);
                Stretch(tickRect, Vector2.zero, new Vector2(0, 1), new Vector2(0, 3), new Vector2(2, -3));
                var tickImg = tickRect.gameObject.AddComponent<Image>();
                tickImg.color = AccentColor;
                tickImg.raycastTarget = false;
                tickImg.gameObject.SetActive(false);

                var desc = Chrome("Description", button.transform, string.Empty, Mathf.Max(11, fontSize - 2));
                desc.alignment = TextAnchor.MiddleLeft;
                desc.horizontalOverflow = HorizontalWrapMode.Overflow;
                desc.supportRichText = true;
                Stretch(desc.rectTransform, Vector2.zero, Vector2.one, new Vector2(180, 2), new Vector2(-10, -2));
                desc.gameObject.SetActive(false);

                var sig = Chrome("Signature", button.transform, string.Empty, Mathf.Max(10, fontSize - 3));
                sig.alignment = TextAnchor.MiddleRight;
                sig.horizontalOverflow = HorizontalWrapMode.Overflow;
                Stretch(sig.rectTransform, new Vector2(1, 0), Vector2.one, new Vector2(-120, 2), new Vector2(-10, -2));
                sig.gameObject.SetActive(false);

                button.gameObject.AddComponent<LayoutElement>();
                completionRows.Add(button);
                completionTicks.Add(tickImg);
                completionDescriptions.Add(desc);
                completionSignatures.Add(sig);
            }
        }

        private void ReleaseView()
        {
            ReleaseVisualViewReferences();
            backdropBlur?.Dispose();
            backdropBlur = null;
            backdropRefreshPending = false;
            panelBackdrop = panelGlassTint = null;
            if (view) Destroy(view);
            view = null;
            fonts?.Dispose();
            fonts = null;
            viewFont = null;
            input = logSearch = rowSelectInput = null;
            scroll = null;
            panel = outputContent = completions = completionList = searchRow = rowSelectOverlay = confirmationRow = actionHint = actionHintTarget = pinnedBar = pinnedContent = statusToast = resizeGrip = modeSwitcherRoot = null;
            completionCaption = fontSizeLabel = emptyOutput = keyboardHint = titleBadge = promptLabel = ghostText = actionHintLabel = confirmationMessage = filterButtonLabel = statusToastLabel = null;
            activeGhostCompletion = string.Empty;
            clearButton = copyButton = fontSmallerButton = fontLargerButton = runButton = cancelButton = followButton = maximizeButton = searchButton = clearSearchButton = confirmButton = pinButton = filterButton = modeTerminalButton = modeQuickButton = modeCommandsButton = null;
            stateIcon = cancelIcon = followIcon = pinIcon = maximizeIcon = null;
            stateHint = followHint = copyHint = pinHint = filterHint = maximizeHint = null;
            compactToolbar = false;
            compactVertical = false;
            pinnedBarVisible = false;
            searchRowYielded = false;
            lastTitleBadgeInitialized = false;
            lastTitleBadgeVisible = false;
            lastTitleBadgeNarrow = false;
            lastTitleBadgeText = string.Empty;
            lastTitleBadgeColor = default;
            chromeLayoutInitialized = false;
            viewCanvas = null;
            viewScaler = null;
            commandHint = null;
            inputOverride = null;
            outputRows = null;
            outputRowInteractables = null;
            completionRows = null;
            completionTicks = null;
            completionDescriptions = null;
            completionSignatures = null;
            cachedCommandSignatures = null;
            cachedSignatureRevision = -1;
            pinnedChipButtons = null;
            hintCorners = null;
            visibleOutput = Array.Empty<ConsoleOutput>();
            visibleOutputClean = Array.Empty<string>();
            visibleOutputRepeatCounts = Array.Empty<int>();
            visibleOutputCount = 0;
            clearSelectionOnFocus = false;
            totalWarningCount = 0;
            totalErrorCount = 0;
        }

        private void UpdateViewLayout(bool force = false)
        {
            bool touch = Application.isMobilePlatform || TouchLayoutPreview;
            bool landscape = Screen.width >= Screen.height;
            UpdateCanvasScalerIfNeeded(force, touch, landscape);
            var area = ((RectTransform)view.transform).rect.size;
            float scale = touch && area.y > area.x ? 1.2f : 1;
            var localScale = new Vector3(scale, scale, 1);
            if (panel.localScale != localScale) panel.localScale = localScale;
            float keyboard = ResolveSoftKeyboardHeight(touch);
            ComputePanelGeometry(area, scale, keyboard, touch, out Vector2 size, out Vector2 position);
            bool showResizeGrip = !touch && !isMaximized;
            if (resizeGrip && resizeGrip.gameObject.activeSelf != showResizeGrip) resizeGrip.gameObject.SetActive(showResizeGrip);
            if (panel.anchoredPosition != position) panel.anchoredPosition = position;
            bool sizeChanged = panel.sizeDelta != size;
            if (sizeChanged)
            {
                panel.sizeDelta = size;
                DismissRowTextSelection();
            }
            UpdateBackdropUv(area);
            SyncChromeLayoutIfNeeded(size.x, size.y, force || sizeChanged);
            RefreshTitleBadge();
            if (!IsOpen || !view || !panel || (!sizeChanged && !force)) return;
            ApplyPostLayoutForCurrentMode(size.x, size.y);
        }

        private void SyncChromeLayoutIfNeeded(float panelWidth, float panelHeight, bool force)
        {
            bool hasSearchRow = (bool)searchRow;
            if (!force && chromeLayoutInitialized &&
                lastChromeWidth == panelWidth &&
                lastChromeHeight == panelHeight &&
                lastChromeViewMode == viewMode &&
                lastChromeSearchVisible == searchVisible &&
                lastChromeSearchRowYielded == searchRowYielded &&
                lastChromeHasSearchRow == hasSearchRow)
                return;
            LayoutModeSwitcher(panelWidth);
            LayoutToolbar(panelWidth, panelHeight);
            chromeLayoutInitialized = true;
            lastChromeWidth = panelWidth;
            lastChromeHeight = panelHeight;
            lastChromeViewMode = viewMode;
            lastChromeSearchVisible = searchVisible;
            lastChromeSearchRowYielded = searchRowYielded;
            lastChromeHasSearchRow = (bool)searchRow;
        }

        private void UpdateCanvasScalerIfNeeded(bool force, bool touch, bool landscape)
        {
            if (!force && usingTouchLayout == touch && usingLandscapeLayout == landscape) return;
            usingTouchLayout = touch;
            usingLandscapeLayout = landscape;
            if (keyboardHint) keyboardHint.gameObject.SetActive(!touch && viewMode == ConsoleViewMode.Terminal);
            viewScaler.referenceResolution = touch
                ? landscape ? new Vector2(854, 480) : new Vector2(480, 854)
                : new Vector2(1280, 720);
            viewScaler.matchWidthOrHeight = touch ? 0 : .5f;
        }

        private float ResolveSoftKeyboardHeight(bool touch) =>
            TestKeyboardHeightOverride.HasValue
                ? Mathf.Max(0f, TestKeyboardHeightOverride.Value)
                : (touch && TouchScreenKeyboard.visible ? TouchScreenKeyboard.area.height / viewCanvas.scaleFactor : 0);

        private void ComputePanelGeometry(Vector2 area, float scale, float keyboard, bool touch, out Vector2 size, out Vector2 position)
        {
            if (isMaximized && !touch)
            {
                size = new Vector2(Mathf.Max(320f, (area.x - 32f) / scale), Mathf.Max(240f, (area.y - keyboard - 32f) / scale));
                position = new Vector2(16f, 16f + keyboard);
                return;
            }
            size = new Vector2(Mathf.Min(preferredSize.x, Mathf.Max(0, area.x - 32) / scale),
                Mathf.Min(preferredSize.y, Mathf.Max(0, area.y - keyboard - 32) / scale));
            if (hasCustomPosition && !touch)
            {
                float maxX = Mathf.Max(16f, area.x - size.x * scale - 16f);
                float maxY = Mathf.Max(16f + keyboard, area.y - size.y * scale - 16f);
                position = new Vector2(Mathf.Clamp(customPosition.x, 16f, maxX), Mathf.Clamp(customPosition.y, 16f + keyboard, maxY));
                customPosition = position;
            }
            else if (!touch)
            {
                float maxX = Mathf.Max(16f, area.x - size.x * scale - 16f);
                float maxY = Mathf.Max(16f + keyboard, area.y - size.y * scale - 16f);
                position = new Vector2(Mathf.Clamp(defaultPosition.x, 16f, maxX), Mathf.Clamp(defaultPosition.y + keyboard, 16f + keyboard, maxY));
            }
            else position = new Vector2(16, 16 + keyboard);
        }

        private void ApplyPostLayoutForCurrentMode(float panelWidth, float panelHeight)
        {
            if (viewMode == ConsoleViewMode.Terminal)
            {
                UpdatePinnedBarVisibility();
                UpdateTopScrollOffsets();
                UpdateHintLayout();
                RefreshCompletions();
                return;
            }
            LayoutVisualViews(panelWidth, panelHeight);
        }

        private void LayoutToolbar(float panelWidth, float panelHeight)
        {
            if (!clearButton || !followButton || !filterButton) return;
            bool inTerminal = viewMode == ConsoleViewMode.Terminal;
            bool hideToolbar = !inTerminal || panelHeight < 248f;
            compactVertical = inTerminal && panelHeight < 248f;
            SetToolbarButtonsActive(!hideToolbar);

            bool compact = panelWidth < 460f;
            bool modeChanged = compact != compactToolbar;
            compactToolbar = compact;

            if (hideToolbar)
            {
                CollapseToolbarAndSearch(inTerminal);
                return;
            }
            bool showSearch = searchVisible && !searchRowYielded;
            if (searchRow && searchRow.gameObject.activeSelf != showSearch) searchRow.gameObject.SetActive(showSearch);
            PositionToolbarButtons(compact, panelWidth);
            if (modeChanged) RefreshFilterButton();
        }

        private void SetToolbarButtonsActive(bool active)
        {
            clearButton.gameObject.SetActive(active);
            copyButton.gameObject.SetActive(active);
            fontSmallerButton.gameObject.SetActive(active);
            fontLargerButton.gameObject.SetActive(active);
            searchButton.gameObject.SetActive(active);
            pinButton.gameObject.SetActive(active);
            filterButton.gameObject.SetActive(active);
            followButton.gameObject.SetActive(active);
        }

        private void CollapseToolbarAndSearch(bool resetSearchFlag)
        {
            if (fontSizeLabel) fontSizeLabel.gameObject.SetActive(false);
            if (resetSearchFlag && searchVisible)
            {
                searchVisible = false;
                if (searchButton) ApplyFlatButtonTint(searchButton, GhostButtonColor, new Color(.16f, .17f, .21f, .88f), new Color(.13f, .14f, .18f, .94f));
            }
            if (searchRow && searchRow.gameObject.activeSelf) searchRow.gameObject.SetActive(false);
        }

        private void PositionToolbarButtons(bool compact, float panelWidth)
        {
            if (compact)
            {
                Stretch((RectTransform)clearButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(10, -76), new Vector2(38, -44));
                Stretch((RectTransform)copyButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(42, -76), new Vector2(70, -44));
                Stretch((RectTransform)fontSmallerButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(74, -76), new Vector2(102, -44));
                Stretch((RectTransform)fontLargerButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(106, -76), new Vector2(134, -44));
                if (fontSizeLabel) fontSizeLabel.gameObject.SetActive(false);
                Stretch((RectTransform)searchButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(138, -76), new Vector2(166, -44));
                Stretch((RectTransform)pinButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(170, -76), new Vector2(198, -44));
                float filterRight = Mathf.Max(246f, Mathf.Min(268f, panelWidth - 46f));
                Stretch((RectTransform)filterButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(202, -76), new Vector2(filterRight, -44));
                Stretch((RectTransform)followButton.transform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-38, -76), new Vector2(-10, -44));
                return;
            }
            Stretch((RectTransform)clearButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(14, -76), new Vector2(44, -48));
            Stretch((RectTransform)copyButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(48, -76), new Vector2(78, -48));
            Stretch((RectTransform)fontSmallerButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(92, -76), new Vector2(122, -48));
            Stretch((RectTransform)fontLargerButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(126, -76), new Vector2(156, -48));
            if (fontSizeLabel) fontSizeLabel.gameObject.SetActive(true);
            Stretch((RectTransform)searchButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(194, -76), new Vector2(224, -48));
            Stretch((RectTransform)pinButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(228, -76), new Vector2(258, -48));
            float fullFilterRight = Mathf.Min(368f, panelWidth - 52f);
            Stretch((RectTransform)filterButton.transform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(268, -75), new Vector2(Mathf.Max(326f, fullFilterRight), -49));
            Stretch((RectTransform)followButton.transform, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-44, -76), new Vector2(-14, -48));
        }

        private void RefreshTitleBadge()
        {
            if (!IsOpen || !view || !titleBadge || !panel) return;
            bool narrow = panel.sizeDelta.x < 420f;
            ResolveTitleBadgeContent(narrow, out string text, out Color color);
            bool visible = !string.IsNullOrEmpty(text);
            if (lastTitleBadgeInitialized && lastTitleBadgeVisible == visible && lastTitleBadgeNarrow == narrow &&
                string.Equals(lastTitleBadgeText, text, StringComparison.Ordinal) && lastTitleBadgeColor == color)
                return;
            lastTitleBadgeInitialized = true;
            lastTitleBadgeVisible = visible;
            lastTitleBadgeNarrow = narrow;
            lastTitleBadgeText = text;
            lastTitleBadgeColor = color;
            PositionTitleBadgeAndToast(visible, narrow, text, color);
        }

        private void ResolveTitleBadgeContent(bool narrow, out string text, out Color color)
        {
            text = string.Empty;
            color = new Color(.62f, .80f, 1f);
            var gate = host ? host.AccessGate : null;
            var snap = gate != null ? gate.Current : ConsoleAccess.Current?.Current;
            if (snap == null || snap.Source == ConsoleAccessSource.Editor || snap.Source == ConsoleAccessSource.DevelopmentBuild)
                return;
            bool isTainted = snap.IsTainted || (ExternalTaintProvider != null && ExternalTaintProvider());
            if (isTainted)
            {
                text = narrow ? "· 禁榜" : "· 已禁榜/成就";
                color = new Color(1f, .74f, .38f);
            }
            else if (snap.Source == ConsoleAccessSource.TrustedPrivateChannel && snap.CanOpenConsole && !string.IsNullOrEmpty(snap.ChannelName))
            {
                text = narrow ? "· QA" : "· " + snap.ChannelName;
            }
        }

        private void PositionTitleBadgeAndToast(bool visible, bool narrow, string text, Color color)
        {
            if (titleBadge.gameObject.activeSelf != visible) titleBadge.gameObject.SetActive(visible);
            float baseLeft = modeSwitcherRoot && modeSwitcherRoot.gameObject.activeSelf ? modeSwitcherRoot.offsetMax.x + 8f : 128f;
            if (visible)
            {
                titleBadge.text = text;
                titleBadge.color = color;
                Stretch(titleBadge.rectTransform, new Vector2(0, 1), new Vector2(0, 1),
                    new Vector2(baseLeft, -37), new Vector2(baseLeft + (narrow ? 54f : 96f), -9));
            }
            if (statusToast)
            {
                float toastLeft = visible ? baseLeft + (narrow ? 58f : 100f) : baseLeft + 2f;
                Stretch(statusToast, new Vector2(0, 1), new Vector2(1, 1), new Vector2(toastLeft, -34), new Vector2(-120, -10));
            }
        }

        private void RefreshMaximizeButton()
        {
            if (!maximizeButton || !maximizeIcon || !maximizeHint) return;
            maximizeIcon.Glyph = isMaximized ? ConsoleGlyph.Restore : ConsoleGlyph.Maximize;
            ApplyFlatButtonTint(maximizeButton, isMaximized ? ActivePillColor : GhostButtonColor, new Color(.18f, .20f, .25f, .92f), new Color(.14f, .15f, .20f, .96f));
            maximizeIcon.color = isMaximized ? AccentColor : new Color(.74f, .77f, .84f);
            maximizeHint.Message = isMaximized ? "还原窗口大小" : "最大化控制台";
            if (resizeGrip) resizeGrip.gameObject.SetActive(!usingTouchLayout && !isMaximized);
            if (actionHintTarget == maximizeHint.transform)
                ShowActionHint((RectTransform)maximizeHint.transform, maximizeHint.Message);
        }

        private void OnPanelDragged(Vector2 delta)
        {
            if (!panel) return;
            if (isMaximized)
            {
                isMaximized = false;
                RefreshMaximizeButton();
            }
            hasCustomPosition = true;
            customPosition = panel.anchoredPosition + delta;
            UpdateViewLayout();
        }

        private void OnPanelResized(Vector2 delta)
        {
            if (!panel || !view) return;
            DismissRowTextSelection();
            if (isMaximized)
            {
                isMaximized = false;
                RefreshMaximizeButton();
            }
            var area = ((RectTransform)view.transform).rect.size;
            float scale = panel.localScale.x > 0.01f ? panel.localScale.x : 1f;
            float maxWidth = Mathf.Max(ConsolePreferencesData.MinPanelWidth, (area.x - 32f) / scale);
            float maxHeight = Mathf.Max(ConsolePreferencesData.MinPanelHeight, (area.y - 32f) / scale);
            float prevHeight = panel.sizeDelta.y;
            float nextWidth = Mathf.Clamp(panel.sizeDelta.x + delta.x / scale, ConsolePreferencesData.MinPanelWidth, maxWidth);
            float nextHeight = Mathf.Clamp(panel.sizeDelta.y - delta.y / scale, ConsolePreferencesData.MinPanelHeight, maxHeight);
            preferredSize = new Vector2(nextWidth, nextHeight);
            if (hasCustomPosition)
            {
                float heightDelta = nextHeight - prevHeight;
                customPosition = new Vector2(panel.anchoredPosition.x, panel.anchoredPosition.y - heightDelta * scale);
            }
            UpdateViewLayout(true);
        }

        private void ChangeFontSize(int delta)
        {
            DismissRowTextSelection();
            fontSize = Mathf.Clamp(fontSize + delta, 12, 28);
            ApplyFontSizeToView();
            SavePreferences();
        }

        private void ApplyFontSizeToView()
        {
            if (!view) return;
            foreach (var row in outputRows) row.fontSize = fontSize;
            foreach (var row in completionRows) row.GetComponentInChildren<Text>(true).fontSize = fontSize;
            if (completionDescriptions != null)
                foreach (var d in completionDescriptions) d.fontSize = Mathf.Max(11, fontSize - 2);
            if (completionSignatures != null)
                foreach (var s in completionSignatures) s.fontSize = Mathf.Max(10, fontSize - 3);
            input.textComponent.fontSize = fontSize;
            ((Text)input.placeholder).fontSize = fontSize;
            if (ghostText) ghostText.fontSize = fontSize;
            if (rowSelectInput && rowSelectInput.textComponent) rowSelectInput.textComponent.fontSize = fontSize;
            fontSizeLabel.text = fontSize.ToString();
            commandHint.SetFontSize(fontSize);
            UpdateHintLayout();
            RefreshCompletions();
            renderedRevision = -1;
        }

        private void AddOutputRow()
        {
            var text = Text("Line", outputContent, "");
            text.raycastTarget = true;
            var interactable = text.gameObject.AddComponent<ConsoleOutputRowInteractable>();
            interactable.Label = text;
            interactable.BaseColor = text.color;
            interactable.Clicked = (idx, seq, dbl) => HandleOutputRowClick(idx, seq, dbl, requirePriorClick: true);
            interactable.HoverEnter = OnOutputRowHoverEnter;
            interactable.HoverExit = HideActionHint;
            outputRows.Add(text);
            outputRowInteractables.Add(interactable);
        }

        private void OnOutputRowHoverEnter(RectTransform rowRect, int rowIndex)
        {
            if (rowIndex < 0 || rowIndex >= visibleOutputCount || rowIndex >= visibleOutput.Length) return;
            string hintText = visibleOutput[rowIndex].IsCommandEcho
                ? "点击回填命令 · 双击重跑"
                : "点击复制本行 · 双击划词选段";
            ShowActionHint(rowRect, hintText);
        }

        private void OpenRowTextSelection(int visibleIndex)
        {
            if (!IsOpen || viewMode != ConsoleViewMode.Terminal || outputRows == null ||
                visibleIndex < 0 || visibleIndex >= outputRows.Count || !scroll || !scroll.viewport)
                return;
            var rowText = outputRows[visibleIndex];
            if (!rowText || !rowText.gameObject.activeSelf || string.IsNullOrEmpty(rowText.text)) return;
            EnsureRowSelectOverlay();
            rowSelectInput.textComponent.fontSize = fontSize;
            rowSelectInput.textComponent.color = rowText.color;
            rowSelectInput.SetTextWithoutNotify(rowText.text);

            var corners = new Vector3[4];
            rowText.rectTransform.GetWorldCorners(corners);
            var minLocal = (Vector2)scroll.viewport.InverseTransformPoint(corners[0]);
            var maxLocal = (Vector2)scroll.viewport.InverseTransformPoint(corners[2]);
            var vpRect = scroll.viewport.rect;
            float left = Mathf.Clamp(minLocal.x - 4f, vpRect.xMin + 4f, vpRect.xMax - 40f);
            float right = Mathf.Clamp(maxLocal.x + 4f, left + 40f, vpRect.xMax - 4f);
            float bottom = Mathf.Clamp(minLocal.y - 3f, vpRect.yMin + 4f, vpRect.yMax - 24f);
            float top = Mathf.Clamp(maxLocal.y + 3f, bottom + 24f, vpRect.yMax - 4f);

            rowSelectOverlay.anchorMin = rowSelectOverlay.anchorMax = new Vector2(.5f, .5f);
            rowSelectOverlay.pivot = Vector2.zero;
            rowSelectOverlay.anchoredPosition = new Vector2(left, bottom);
            rowSelectOverlay.sizeDelta = new Vector2(right - left, top - bottom);
            rowSelectOverlay.SetAsLastSibling();
            rowSelectOverlay.gameObject.SetActive(true);
            rowSelectInput.Select();
            rowSelectInput.ActivateInputField();
            rowSelectInput.caretPosition = 0;
            rowSelectInput.selectionAnchorPosition = 0;
            rowSelectInput.selectionFocusPosition = rowSelectInput.text.Length;
        }

        private void EnsureRowSelectOverlay()
        {
            if (rowSelectOverlay && rowSelectInput) return;
            rowSelectOverlay = Rect("RowSelectOverlay", scroll.viewport);
            rowSelectOverlay.gameObject.AddComponent<RectMask2D>();
            var bg = Surface(rowSelectOverlay, new Color(.065f, .076f, .106f, .96f), 4);
            bg.BorderWidth = 1f;
            bg.BorderColor = AccentColor;
            rowSelectInput = rowSelectOverlay.gameObject.AddComponent<ConsoleInputField>();
            rowSelectInput.targetGraphic = bg;
            rowSelectInput.readOnly = true;
            rowSelectInput.lineType = InputField.LineType.MultiLineSubmit;
            rowSelectInput.customCaretColor = true;
            rowSelectInput.caretColor = AccentColor;
            rowSelectInput.selectionColor = new Color(.36f, .46f, .86f, .54f);
            rowSelectInput.ShouldSwallowKeyEvent = evt => evt != null && !IsComposing && (evt.keyCode == KeyCode.Escape || ShouldSwallowToggleEvent(evt.keyCode, evt.character));
            rowSelectInput.onEndEdit.AddListener(_ => DismissRowTextSelection());
            var txt = Text("Text", rowSelectOverlay, string.Empty);
            txt.alignment = TextAnchor.UpperLeft;
            Stretch(txt.rectTransform, Vector2.zero, Vector2.one, new Vector2(4, 2), new Vector2(-4, -2));
            rowSelectInput.textComponent = txt;
            rowSelectOverlay.gameObject.SetActive(false);
        }

        private void DismissRowTextSelection()
        {
            if (rowSelectOverlay && rowSelectOverlay.gameObject.activeSelf)
                rowSelectOverlay.gameObject.SetActive(false);
        }

        private void ShowToast(string message)
        {
            if (!statusToast || !statusToastLabel) return;
            statusToastLabel.text = message ?? string.Empty;
            statusToast.gameObject.SetActive(!string.IsNullOrEmpty(message));
            toastHideAt = Time.unscaledTime + 2.0f;
        }

        private void UpdateToastVisibility()
        {
            if (statusToast && statusToast.gameObject.activeSelf && Time.unscaledTime >= toastHideAt)
                statusToast.gameObject.SetActive(false);
        }

        private void TogglePinActiveCommand()
        {
            string candidate = input ? input.text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(candidate) && host && host.Session != null)
            {
                var history = host.Session.GetHistory();
                if (history.Length > 0) candidate = history[history.Length - 1];
            }
            if (string.IsNullOrEmpty(candidate))
            {
                ShowToast("先输入或执行一条命令再收藏");
                return;
            }
            TogglePinCommand(candidate);
        }

        private void RefreshPinButton()
        {
            if (!pinButton || !pinIcon || !pinHint) return;
            string candidate = input ? input.text.Trim() : string.Empty;
            if (string.IsNullOrEmpty(candidate) && host && host.Session != null)
            {
                var history = host.Session.GetHistory();
                if (history.Length > 0) candidate = history[history.Length - 1];
            }
            bool pinned = !string.IsNullOrEmpty(candidate) && FindPinnedIndex(candidate) >= 0;
            pinIcon.Glyph = pinned ? ConsoleGlyph.Pinned : ConsoleGlyph.Pin;
            pinIcon.color = pinned ? new Color(.95f, .78f, .38f) : new Color(.74f, .77f, .84f);
            ApplyFlatButtonTint(pinButton, pinned ? ActivePillColor : GhostButtonColor, new Color(.18f, .20f, .25f, .92f), new Color(.14f, .15f, .20f, .96f));
            pinHint.Message = pinned ? "取消收藏当前命令" : "收藏当前或最近命令";
        }

        private void RebuildPinnedChips()
        {
            if (!pinnedBar || !pinnedContent) return;
            for (int i = 0; i < pinnedChipButtons.Count; i++)
                if (pinnedChipButtons[i]) Destroy(pinnedChipButtons[i].gameObject);
            pinnedChipButtons.Clear();

            float cursorX = 0f;
            const float chipHeight = 26f;
            const float spacing = 6f;
            for (int i = 0; i < pinnedEntries.Count; i++)
            {
                var entry = pinnedEntries[i];
                string text = "★ " + entry.DisplayLabel;
                float width = Mathf.Clamp(EstimateChipWidth(text), 62f, 184f);

                string capturedCmd = entry.Command;
                var chip = MakeButton(pinnedContent, "PinnedChip_" + i, text, new Vector2(0, 0.5f),
                    new Vector2(cursorX, -chipHeight * 0.5f), new Vector2(cursorX + width, chipHeight * 0.5f),
                    () => _ = TryInteractiveSubmit(capturedCmd, clearDraft: false), 11);
                chip.targetGraphic.color = SurfaceColor;
                var chipText = chip.GetComponentInChildren<Text>(true);
                chipText.color = TextColor;
                Hint(chip.gameObject, capturedCmd + " · 点击执行 · 右键取消收藏");
                var rightClick = chip.gameObject.AddComponent<ConsolePinChipRightClick>();
                rightClick.RightClicked = () => UnpinCommand(capturedCmd);
                pinnedChipButtons.Add(chip);
                cursorX += width + spacing;
            }
            pinnedContent.sizeDelta = new Vector2(Mathf.Max(0f, cursorX - spacing), 0f);
            UpdatePinnedBarVisibility();
        }

        private void UpdatePinnedBarVisibility()
        {
            if (!pinnedBar || !pinnedContent) return;
            if (HideTopBarsOutsideTerminal()) return;
            float panelHeight = panel ? panel.sizeDelta.y : preferredSize.y;
            int choiceCount = GetActivePopupChoiceCount();
            bool hasPopupChoices = choiceCount > 0;
            float navChrome = choiceCount > 1 ? 32f : 8f;
            float rowHeight = fontSize + 10;
            float popupReserve = hasPopupChoices ? (navChrome + rowHeight + 12f) : 48f;

            // R3-I1: Yield searchRow cleanly when popup choices cannot fit below an open search row.
            searchRowYielded = !compactVertical && searchVisible && hasPopupChoices &&
                (panelHeight - 126f - (94f + HintHeight) < navChrome + rowHeight);
            bool effectiveSearch = !compactVertical && searchVisible && !searchRowYielded;
            if (searchRow && searchRow.gameObject.activeSelf != effectiveSearch) searchRow.gameObject.SetActive(effectiveSearch);

            float baseChromeTop = compactVertical ? 42f : (effectiveSearch ? 126f : 86f);
            bool show = !compactVertical && pinnedEntries.Count > 0 && panelHeight >= baseChromeTop + 36f + 94f + HintHeight + popupReserve;
            pinnedBarVisible = show;
            if (pinnedBar.gameObject.activeSelf != show) pinnedBar.gameObject.SetActive(show);
            UpdateTopScrollOffsets();
        }

        private bool HideTopBarsOutsideTerminal()
        {
            if (viewMode == ConsoleViewMode.Terminal) return false;
            pinnedBarVisible = false;
            if (pinnedBar.gameObject.activeSelf) pinnedBar.gameObject.SetActive(false);
            if (searchRow && searchRow.gameObject.activeSelf) searchRow.gameObject.SetActive(false);
            return true;
        }

        private int GetActivePopupChoiceCount() =>
            shownPrompt != null && shownPrompt.Options.Count > 0
                ? shownPrompt.Options.Count
                : (currentCompletions?.Items.Count ?? 0);

        private static float EstimateChipWidth(string text) =>
            ConsoleVisualCatalogHelper.MeasureDisplayUnits(text) * 7.8f + 18f;

        private void CycleOutputLevelFilter()
        {
            var next = outputLevelFilter == ConsoleOutputLevelFilter.All
                ? ConsoleOutputLevelFilter.WarningsAndErrors
                : outputLevelFilter == ConsoleOutputLevelFilter.WarningsAndErrors
                    ? ConsoleOutputLevelFilter.ErrorsOnly
                    : ConsoleOutputLevelFilter.All;
            SetOutputLevelFilter(next);
        }

        private void RefreshFilterButton()
        {
            if (!filterButton || !filterButtonLabel) return;
            int warnAndErr = totalWarningCount + totalErrorCount;
            switch (outputLevelFilter)
            {
                case ConsoleOutputLevelFilter.WarningsAndErrors:
                    filterButtonLabel.text = !compactToolbar && warnAndErr > 0 ? "警告+ " + warnAndErr : "警告+";
                    filterButtonLabel.color = new Color(1f, .84f, .44f);
                    filterButton.targetGraphic.color = SelectedColor;
                    if (filterHint) filterHint.Message = "日志级别：警告与错误 · 点击切换";
                    break;
                case ConsoleOutputLevelFilter.ErrorsOnly:
                    filterButtonLabel.text = !compactToolbar && totalErrorCount > 0 ? "错误 " + totalErrorCount : "错误";
                    filterButtonLabel.color = new Color(1f, .52f, .52f);
                    filterButton.targetGraphic.color = new Color(.36f, .16f, .18f, .94f);
                    if (filterHint) filterHint.Message = "日志级别：仅错误 · 点击切换";
                    break;
                default:
                    if (compactToolbar)
                        filterButtonLabel.text = "全部";
                    else if (totalErrorCount > 0 && totalWarningCount > 0)
                        filterButtonLabel.text = "全部 · " + totalWarningCount + "警 " + totalErrorCount + "错";
                    else if (totalErrorCount > 0)
                        filterButtonLabel.text = "全部 · " + totalErrorCount + "错";
                    else if (totalWarningCount > 0)
                        filterButtonLabel.text = "全部 · " + totalWarningCount + "警";
                    else
                        filterButtonLabel.text = "全部";
                    filterButtonLabel.color = totalErrorCount > 0 ? new Color(1f, .76f, .76f) : TextColor;
                    filterButton.targetGraphic.color = SurfaceColor;
                    if (filterHint) filterHint.Message = "日志级别：全部 · 点击切换";
                    break;
            }
            if (filterHint && actionHintTarget == filterHint.transform)
                ShowActionHint((RectTransform)filterHint.transform, filterHint.Message);
        }

        private float GetOutputTopInset()
        {
            bool effectiveSearch = !compactVertical && searchVisible && !searchRowYielded;
            float baseTop = compactVertical ? 42f : ((effectiveSearch ? 126f : 86f) + PinnedBarOffset);
            if (!panel) return baseTop;
            float available = panel.sizeDelta.y - (90f + HintHeight);
            if (available <= 0f) return 0f;
            float maxTop = Mathf.Max(42f, available - 12f);
            return Mathf.Min(baseTop, Mathf.Min(maxTop, available));
        }

        private void UpdateTopScrollOffsets()
        {
            if (viewMode != ConsoleViewMode.Terminal)
            {
                if (scroll && scroll.gameObject.activeSelf) scroll.gameObject.SetActive(false);
                return;
            }
            float pinOffset = PinnedBarOffset;
            if (searchRow)
                Stretch(searchRow, new Vector2(0, 1), Vector2.one, new Vector2(12, -118 - pinOffset), new Vector2(-12, -86 - pinOffset));
            if (scroll)
            {
                var rt = scroll.GetComponent<RectTransform>();
                float panelH = panel ? panel.sizeDelta.y : preferredSize.y;
                float bottomInset = Mathf.Min(90f + HintHeight, Mathf.Max(0f, panelH));
                float topInset = GetOutputTopInset();
                if (bottomInset + topInset > panelH)
                    topInset = Mathf.Max(0f, panelH - bottomInset);
                rt.offsetMin = new Vector2(12, bottomInset);
                rt.offsetMax = new Vector2(-12, -topInset);
                bool showScroll = (panelH - bottomInset - topInset) > 1f;
                if (scroll.gameObject.activeSelf != showScroll) scroll.gameObject.SetActive(showScroll);
            }
        }

        private void UpdateHintLayout()
        {
            if (commandHint == null) return;
            commandHint.Root.offsetMax = new Vector2(-12, 84 + commandHint.Height);
            UpdateTopScrollOffsets();
            if (completions) completions.offsetMin = new Vector2(12, 90 + HintHeight);
        }

        private void ShowCommandHint(ConsoleCommandHint hint)
        {
            bool wasVisible = commandHint.IsVisible;
            if (hint == null && !wasVisible) return;
            commandHint.Show(hint);
            if (wasVisible != commandHint.IsVisible)
            {
                UpdatePinnedBarVisibility();
                UpdateHintLayout();
            }
        }

        private void RefreshPrompt(ConsolePrompt request)
        {
            if (ReferenceEquals(shownPrompt, request)) return;
            shownPrompt = request;
            if (request != null)
            {
                if (viewMode != ConsoleViewMode.Terminal)
                    SetViewMode(ConsoleViewMode.Terminal);
                CancelCompletion();
                EnsureConfirmationRow();
                confirmationMessage.text = request.Message;
                confirmationRow.gameObject.SetActive(true);
                confirmButton.gameObject.SetActive(request is ConsoleConfirmation);
                selectedCompletion = 0;
                RefreshCompletions();
            }
            else if (confirmationRow)
            {
                confirmationRow.gameObject.SetActive(false);
                if (IsOpen) InputChanged(input.text);
            }
            UpdateHintLayout();
        }

        private void EnsureConfirmationRow()
        {
            if (confirmationRow) return;
            confirmationRow = Rect("Confirmation", panel);
            Stretch(confirmationRow, Vector2.zero, new Vector2(1, 0), new Vector2(12, 84), new Vector2(-12, 84 + ConfirmationHeight));
            Surface(confirmationRow, SurfaceColor, 5).raycastTarget = false;
            confirmationMessage = Chrome("Question", confirmationRow, string.Empty, 14);
            Stretch(confirmationMessage.rectTransform, Vector2.zero, Vector2.one, new Vector2(10, 4), new Vector2(-145, -4));
            var anchor = new Vector2(1, 0);
            MakeButton(confirmationRow, "Decline", "返回", anchor, new Vector2(-136, 5), new Vector2(-74, 41),
                () => RespondToPrompt(null, false), 14);
            confirmButton = MakeButton(confirmationRow, "Confirm", "确认", anchor, new Vector2(-68, 5), new Vector2(-6, 41),
                () => RespondToPrompt("yes", false), 14);
            confirmButton.targetGraphic.color = SelectedColor;
        }

        private void RespondToPrompt(string choice, bool clearInput)
        {
            if (!IsOpen || !host || interaction?.Respond(shownPrompt, host.CreateCaller(), choice) != true) return;
            if (clearInput)
            {
                input.SetTextWithoutNotify(string.Empty);
                input.caretPosition = 0;
                observedCaret = 0;
            }
            RefreshPrompt(interaction.PendingPrompt);
        }

        private void ToggleFollow()
        {
            followOutput = !followOutput;
            RefreshFollowButton();
            if (followOutput) { Canvas.ForceUpdateCanvases(); scroll.verticalNormalizedPosition = 0; }
        }

        private void RefreshFollowButton()
        {
            followIcon.Glyph = followOutput ? ConsoleGlyph.Follow : ConsoleGlyph.FollowPaused;
            followHint.Message = followOutput ? "自动跟随新日志：开 · 点击暂停" : "自动跟随新日志：关 · 点击恢复";
            ApplyFlatButtonTint(followButton, followOutput ? ActivePillColor : GhostButtonColor, new Color(.18f, .20f, .25f, .92f), new Color(.14f, .15f, .20f, .96f));
            followIcon.color = followOutput ? AccentColor : MutedColor;
            if (actionHintTarget == followHint.transform) ShowActionHint((RectTransform)followHint.transform, followHint.Message);
        }

        private void RefreshActivityState()
        {
            bool running = host.Session.IsRunning;
            stateIcon.Glyph = running ? ConsoleGlyph.Running : ConsoleGlyph.Ready;
            stateIcon.color = running ? new Color(.94f, .75f, .42f) : AccentColor;
            stateHint.Message = running ? "正在执行 · 可用停止按钮取消" : "就绪";
            if (actionHintTarget == stateIcon.rectTransform) ShowActionHint(stateIcon.rectTransform, stateHint.Message);
            cancelButton.interactable = running;
            cancelIcon.color = running ? new Color(1, .65f, .57f) : new Color(.33f, .40f, .46f);
        }

        private ConsoleActionHint Hint(GameObject owner, string message)
        {
            var result = owner.AddComponent<ConsoleActionHint>(); result.Message = message;
            result.Show = ShowActionHint; result.Hide = HideActionHint;
            return result;
        }

        private void ShowActionHint(RectTransform target, string message)
        {
            if (!IsOpen || string.IsNullOrEmpty(message)) return;
            if (!actionHint)
            {
                actionHint = Rect("ActionHint", panel);
                actionHint.gameObject.SetActive(false);
                actionHint.anchorMin = actionHint.anchorMax = actionHint.pivot = Vector2.zero;
                Surface(actionHint, new Color(.13f, .145f, .18f, .97f), 5).raycastTarget = false;
                actionHintLabel = Chrome("HintText", actionHint, "", 12);
                Stretch(actionHintLabel.rectTransform, Vector2.zero, Vector2.one, new Vector2(10, 0), new Vector2(-10, 0));
            }
            actionHintTarget = target; actionHintLabel.text = message;
            float width = Mathf.Min(actionHintLabel.preferredWidth + 20, Mathf.Max(1, panel.rect.width - 16));
            actionHint.sizeDelta = new Vector2(width, 30);
            target.GetWorldCorners(hintCorners ??= new Vector3[4]);
            var above = (Vector2)panel.InverseTransformPoint(hintCorners[1]);
            var below = (Vector2)panel.InverseTransformPoint(hintCorners[0]);
            float y = above.y + 6;
            if (y + 30 > panel.rect.yMax - 8) y = below.y - 36;
            actionHint.anchoredPosition = new Vector2(Mathf.Clamp(above.x, 8, Mathf.Max(8, panel.rect.width - width - 8)),
                Mathf.Clamp(y, 8, Mathf.Max(8, panel.rect.height - 38)));
            actionHint.SetAsLastSibling(); actionHint.gameObject.SetActive(true);
        }

        private void HideActionHint(RectTransform target)
        {
            if (actionHintTarget != target) return;
            ClearActionHint();
        }

        private void ClearActionHint()
        {
            actionHintTarget = null;
            if (actionHint) actionHint.gameObject.SetActive(false);
        }

        private void CopyOutput() => CopyText(GetFilteredOutputText());

        private void CopyText(string text)
        {
            string safe = text ?? string.Empty;
            if (CopyToClipboard != null) CopyToClipboard(safe);
            else GUIUtility.systemCopyBuffer = safe;
        }

        public string GetFilteredOutputText()
        {
            if (!host || host.Session == null) return string.Empty;
            var values = host.Session.GetOutput();
            var lines = new System.Collections.Generic.List<string>(values.Length);
            for (int i = 0; i < values.Length; i++)
                if (MatchesOutput(values[i])) lines.Add(ConsoleVisualCatalogHelper.SanitizeRichTextTags(values[i].Message ?? string.Empty));
            return string.Join("\n", lines);
        }

        private bool MatchesOutput(ConsoleOutput value) =>
            MatchesOutputWithClean(value, ConsoleVisualCatalogHelper.SanitizeRichTextTags(value.Message ?? string.Empty));

        private bool MatchesOutputWithClean(ConsoleOutput value, string cleanMessage)
        {
            if (outputLevelFilter == ConsoleOutputLevelFilter.WarningsAndErrors && value.Level == ConsoleOutputLevel.Info)
                return false;
            if (outputLevelFilter == ConsoleOutputLevelFilter.ErrorsOnly && value.Level != ConsoleOutputLevel.Error)
                return false;
            return string.IsNullOrEmpty(outputQuery)
                || cleanMessage.IndexOf(outputQuery, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void UpdateCopyHintMessage()
        {
            if (!copyHint) return;
            bool filtered = outputQuery.Length > 0 || outputLevelFilter != ConsoleOutputLevelFilter.All;
            copyHint.Message = !filtered ? "复制全部日志" : "复制筛选日志";
            if (actionHintTarget == copyHint.transform) ShowActionHint((RectTransform)copyHint.transform, copyHint.Message);
        }

        private void SetOutputQuery(string value)
        {
            outputQuery = value ?? string.Empty;
            renderedRevision = -1;
            clearSearchButton.interactable = outputQuery.Length > 0;
            UpdateCopyHintMessage();
        }

        private void ToggleLogSearch()
        {
            if (!searchVisible && compactVertical)
            {
                ShowToast("窗口过矮，拉高后可搜索");
                return;
            }
            ApplyLogSearchVisibility(!searchVisible);
            CancelCompletion();
            if (searchVisible && searchRow && searchRow.gameObject.activeSelf) { logSearch.Select(); logSearch.ActivateInputField(); }
            else
            {
                if (logSearch) logSearch.SetTextWithoutNotify(string.Empty);
                SetOutputQuery(string.Empty);
                input.Select(); input.ActivateInputField();
            }
            renderedRevision = -1;
        }

        private void ApplyLogSearchVisibility(bool visible)
        {
            if (visible && compactVertical)
            {
                visible = false;
            }
            searchVisible = visible;
            if (visible && !searchRow)
            {
                searchRow = Rect("LogSearchRow", panel);
                searchRow.gameObject.SetActive(false);
                Stretch(searchRow, new Vector2(0, 1), Vector2.one, new Vector2(12, -118), new Vector2(-12, -86));
                logSearch = MakeInput(searchRow, "LogSearch", "查找日志…", 13, 256);
                logSearch.ShouldSwallowKeyEvent = ShouldSwallowSearchInputEvent;
                Stretch(logSearch.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-38, 0));
                logSearch.onValueChanged.AddListener(SetOutputQuery);
                clearSearchButton = MakeIconButton(searchRow, "清除搜索", ConsoleGlyph.Close, "清除搜索条件", Vector2.one,
                    new Vector2(-32, -32), Vector2.zero, () => { logSearch.text = string.Empty; logSearch.Select(); logSearch.ActivateInputField(); });
                logSearch.SetTextWithoutNotify(outputQuery);
                SetOutputQuery(outputQuery);
            }
            if (searchRow) searchRow.gameObject.SetActive(visible && !compactVertical && !searchRowYielded);
            ApplyFlatButtonTint(searchButton, visible ? ActivePillColor : GhostButtonColor, new Color(.18f, .20f, .25f, .92f), new Color(.14f, .15f, .20f, .96f));
            var searchIcon = searchButton.GetComponentInChildren<ConsoleIcon>();
            if (searchIcon) searchIcon.color = visible ? AccentColor : new Color(.74f, .77f, .84f);
            UpdatePinnedBarVisibility();
            UpdateTopScrollOffsets();
        }

        private void FocusInputAfterAction()
        {
            if (!IsOpen || !input || viewMode != ConsoleViewMode.Terminal) return;
            var events = UnityEngine.EventSystems.EventSystem.current;
            var target = logSearch && events && events.currentSelectedGameObject == logSearch.gameObject ? logSearch : input;
            target.ActivateInputField();
        }

        private Text Text(string name, Transform parent, string value)
        {
            var rect = Rect(name, parent); var text = rect.gameObject.AddComponent<Text>();
            text.font = viewFont; text.fontSize = fontSize; text.color = TextColor; text.text = value;
            text.supportRichText = false; text.horizontalOverflow = HorizontalWrapMode.Wrap; text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        private ConsoleInputField MakeInput(Transform parent, string name, string placeholder, int size, int limit)
        {
            var rect = Rect(name, parent);
            var background = Surface(rect, InputSurfaceColor, 5);
            background.BorderWidth = 1f;
            background.BorderColor = DividerColor;
            var field = rect.gameObject.AddComponent<ConsoleInputField>();
            field.targetGraphic = background; field.characterLimit = limit;
            field.customCaretColor = true; field.caretColor = AccentColor;
            field.selectionColor = new Color(.35f, .42f, .72f, .42f);
            var value = Text("Text", rect, ""); value.fontSize = size; value.alignment = TextAnchor.MiddleLeft;
            Stretch(value.rectTransform, Vector2.zero, Vector2.one, new Vector2(10, 3), new Vector2(-10, -3));
            field.textComponent = value;
            var hint = Text("Placeholder", rect, placeholder); hint.fontSize = size; hint.alignment = TextAnchor.MiddleLeft; hint.color = MutedColor;
            Stretch(hint.rectTransform, Vector2.zero, Vector2.one, new Vector2(10, 3), new Vector2(-10, -3));
            field.placeholder = hint;
            return field;
        }

        private Text Chrome(string name, Transform parent, string value, int size = 12)
        {
            var text = Text(name, parent, value); text.fontSize = size; text.alignment = TextAnchor.MiddleLeft;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return text;
        }

        private Button MakeButton(Transform parent, string name, string label, Vector2 anchor, Vector2 min, Vector2 max, Action action, int size = 12)
        {
            var button = ButtonFrame(parent, name, anchor, min, max, action);
            var text = Chrome("Label", button.transform, label, size); text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            return button;
        }

        private Button MakeIconButton(Transform parent, string name, ConsoleGlyph glyph, string hint, Vector2 anchor, Vector2 min, Vector2 max, Action action)
        {
            var button = ButtonFrame(parent, name, anchor, min, max, action);
            var graphic = Icon("Icon", button.transform, glyph);
            graphic.rectTransform.anchorMin = graphic.rectTransform.anchorMax = new Vector2(.5f, .5f);
            graphic.rectTransform.sizeDelta = new Vector2(20, 20);
            Hint(button.gameObject, hint);
            return button;
        }

        private static ConsoleIcon Icon(string name, Transform parent, ConsoleGlyph glyph)
        {
            var result = Rect(name, parent).gameObject.AddComponent<ConsoleIcon>(); result.Glyph = glyph;
            result.color = new Color(.78f, .82f, .89f); result.raycastTarget = false;
            return result;
        }

        private Button ButtonFrame(Transform parent, string name, Vector2 anchor, Vector2 min, Vector2 max, Action action)
        {
            var rect = Rect(name, parent); Stretch(rect, anchor, anchor, min, max);
            var image = Surface(rect, SurfaceColor, 4);
            var button = rect.gameObject.AddComponent<Button>(); button.targetGraphic = image;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = button.colors; colors.highlightedColor = new Color(1.3f, 1.3f, 1.3f); colors.pressedColor = new Color(.78f, .82f, .90f); colors.disabledColor = new Color(.55f, .59f, .65f, .5f); colors.fadeDuration = .08f; button.colors = colors;
            button.onClick.AddListener(() => { action(); FocusInputAfterAction(); });
            return button;
        }

        private static ConsoleSurface Surface(RectTransform rect, Color color, float radius)
        { var graphic = rect.gameObject.AddComponent<ConsoleSurface>(); graphic.Radius = radius; graphic.color = color; return graphic; }

        private static RectTransform Rect(string name, Transform parent)
        { var result = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>(); result.SetParent(parent, false); return result; }
        private static void Stretch(RectTransform rect, Vector2 min, Vector2 max, Vector2 offsetMin, Vector2 offsetMax)
        { rect.anchorMin = min; rect.anchorMax = max; rect.offsetMin = offsetMin; rect.offsetMax = offsetMax; }

        public void RefreshBackdropBlur(Camera sourceCamera = null)
        {
            if (!IsOpen || !view || !panelBackdrop || !panelGlassTint) return;
            if (!BackdropBlurEnabled)
            {
                ReleaseBackdropBlurTextures();
                return;
            }
            backdropBlur ??= new ConsoleBackdropBlur();
            var area = ((RectTransform)view.transform).rect.size;
            float aspect = area.x > 1f && area.y > 1f ? area.x / area.y : 0f;
            bool captured = backdropBlur.TryCapture(sourceCamera, aspect);
            panelBackdrop.BackdropTexture = captured ? backdropBlur.Texture : null;
            panelBackdrop.color = captured ? Color.white : GhostButtonColor;
            panelGlassTint.color = captured ? PanelFillColor : PanelFallbackFillColor;
            UpdateBackdropUv(area);
        }

        private void ReleaseBackdropBlurTextures()
        {
            backdropRefreshPending = false;
            backdropBlur?.ReleaseTextures();
            if (panelBackdrop) { panelBackdrop.BackdropTexture = null; panelBackdrop.color = GhostButtonColor; }
            if (panelGlassTint) panelGlassTint.color = PanelFallbackFillColor;
        }

        private void ConsumePendingBackdropRefresh()
        {
            if (!backdropRefreshPending) return;
            backdropRefreshPending = false;
            RefreshBackdropBlur();
        }

        private void UpdateBackdropUv(Vector2 area)
        {
            if (!panelBackdrop || !panelBackdrop.BackdropTexture || !panel || area.x <= 1f || area.y <= 1f) return;
            float scale = panel.localScale.x > 0.01f ? panel.localScale.x : 1f;
            float xMin = Mathf.Clamp01(panel.anchoredPosition.x / area.x);
            float yMin = Mathf.Clamp01(panel.anchoredPosition.y / area.y);
            float xMax = Mathf.Clamp01((panel.anchoredPosition.x + panel.sizeDelta.x * scale) / area.x);
            float yMax = Mathf.Clamp01((panel.anchoredPosition.y + panel.sizeDelta.y * scale) / area.y);
            var next = UnityEngine.Rect.MinMaxRect(xMin, yMin, xMax, yMax);
            if (panelBackdrop.BackdropUvRect != next)
            {
                panelBackdrop.BackdropUvRect = next;
                panelBackdrop.SetVerticesDirty();
            }
        }
    }

    internal sealed class ConsoleInputField : InputField
    {
        private readonly Event interceptedEvent = new Event();
        public Func<Event, bool> ShouldSwallowKeyEvent;
        public bool KeepActiveOnSubmit;

        public override void OnUpdateSelected(BaseEventData eventData)
        {
            if (!isFocused)
                return;

            bool consumedEvent = false;
            while (Event.PopEvent(interceptedEvent))
            {
                if (ProcessInterceptedEvent(interceptedEvent))
                    consumedEvent = true;
            }

            if (consumedEvent)
                UpdateLabel();

            eventData?.Use();
        }

        internal bool ProcessInterceptedEvent(Event evt)
        {
            if (evt == null) return false;

            if (evt.rawType == EventType.KeyDown)
            {
                if (ShouldSwallowKeyEvent != null && ShouldSwallowKeyEvent(evt))
                    return true;

                var shouldContinue = KeyPressed(evt);
                if (shouldContinue == EditState.Finish)
                {
                    if (evt.keyCode != KeyCode.Escape)
                        SendOnSubmit();

                    if (!KeepActiveOnSubmit || evt.keyCode == KeyCode.Escape)
                        DeactivateInputField();
                    return true;
                }

                UpdateLabel();
                return true;
            }

            if (evt.type == EventType.ValidateCommand || evt.type == EventType.ExecuteCommand)
            {
                if (evt.commandName == "SelectAll")
                {
                    SelectAll();
                    return true;
                }
            }

            return false;
        }
    }
}
