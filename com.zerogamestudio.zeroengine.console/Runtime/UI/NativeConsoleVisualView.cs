using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    public sealed partial class NativeConsole
    {
        private static readonly Color ModeTrackColor = new Color(.14f, .16f, .21f, .52f);
        private static readonly Color SidebarTintColor = new Color(.020f, .024f, .034f, .34f);
        private static readonly Color SubtleHairlineColor = new Color(.72f, .77f, .88f, .10f);
        private static readonly Color FlatTileDisabledColor = new Color(.10f, .11f, .15f, .36f);
        private static readonly Color FlatFormBgColor = new Color(.028f, .032f, .044f, .48f);
        private static readonly Color ChipActiveBgColor = new Color(.28f, .34f, .54f, .82f);
        private static readonly Color HoverTintColor = new Color(.24f, .27f, .36f, .74f);
        private static readonly Color PressTintColor = new Color(.18f, .20f, .28f, .84f);
        private static readonly Color SecondaryTextColor = new Color(.79f, .82f, .88f);

        private sealed class ParameterFieldBinding
        {
            public int Index;
            public Func<string> ReadValue;
            public Action<string> WriteValue;
            public RectTransform CandidateContainer;
            public readonly List<ConsoleCompletionItem> AllCandidates = new List<ConsoleCompletionItem>();
            public string CurrentFilter = string.Empty;
            public bool Expanded;
        }

        private sealed class PendingParameterCompletion { public int Generation; public ParameterFieldBinding Field; public Task<ConsoleCompletions> Task; }
        private sealed class ActiveVisualForm { public ConsoleCommand Command; public readonly List<ParameterFieldBinding> Fields = new List<ParameterFieldBinding>(); public Text PreviewLabel; public Action RefreshPreview; }
        private struct DynamicSectionBinding { public ConsoleQuickSection Section; public RectTransform Container; public float InnerWidth; }

        private RectTransform visualStatusBar, quickPanelRoot, quickSidebarRoot, quickSidebarDivider, quickTabListContent, quickBodyRoot, quickBodyContent;
        private RectTransform commandsPanelRoot, commandGroupColumn, commandGroupDivider, commandGroupListContent, commandListColumn, commandListDivider, commandListContent, commandDetailColumn, commandDetailContent;
        private ScrollRect quickTabScroll, quickBodyScroll, commandGroupScroll, commandListScroll, commandDetailScroll;
        private ConsoleSurface visualStatusDot;
        private Text visualStatusCommandLabel, visualStatusResultLabel, commandMatchCountLabel;
        private ConsoleActionHint visualStatusCommandHint, visualStatusResultHint;
        private ConsoleInputField commandSearchInput;
        private Button commandSearchClearButton;
        private string selectedQuickTabId = string.Empty, commandSearchQuery = string.Empty, selectedCommandGroupKey = string.Empty, selectedCommandId = string.Empty;
        private long renderedQuickRevision = -1, renderedCatalogRevision = -1;
        private bool quickWideCards = true, commandsShowGroups = true;
        private float currentCommandListWidth = 236f, renderedCommandListWidth = -1f;
        private int visualFormGeneration;
        private CancellationTokenSource visualCompletionCts;
        private readonly List<PendingParameterCompletion> pendingParamCompletions = new List<PendingParameterCompletion>();
        private readonly List<DynamicSectionBinding> quickDynamicSections = new List<DynamicSectionBinding>();

        private void BuildModeSwitcher()
        {
            modeSwitcherRoot = Rect("ModeSwitcher", panel);
            Stretch(modeSwitcherRoot, new Vector2(0, 1), new Vector2(0, 1), new Vector2(134, -35), new Vector2(306, -9));
            Surface(modeSwitcherRoot, ModeTrackColor, 6).raycastTarget = false;
            modeTerminalButton = MakeVisualButton(modeSwitcherRoot, "ModeTab_Terminal", "终端", GhostButtonColor, MutedColor, 12, () => SetViewMode(ConsoleViewMode.Terminal));
            modeQuickButton = MakeVisualButton(modeSwitcherRoot, "ModeTab_Quick", "快捷", GhostButtonColor, MutedColor, 12, () => SetViewMode(ConsoleViewMode.Quick));
            modeCommandsButton = MakeVisualButton(modeSwitcherRoot, "ModeTab_Commands", "命令", GhostButtonColor, MutedColor, 12, () => SetViewMode(ConsoleViewMode.Commands));
            Hint(modeTerminalButton.gameObject, "命令行终端"); Hint(modeQuickButton.gameObject, "高频可视化快捷面板"); Hint(modeCommandsButton.gameObject, "全量命令自动表单");
            RefreshModeSwitcher();
        }

        private void LayoutModeSwitcher(float panelWidth)
        {
            if (!modeSwitcherRoot || !modeTerminalButton || !modeQuickButton || !modeCommandsButton) return;
            bool compact = panelWidth < 500f;
            float left = compact ? 120f : 134f, width = compact ? Mathf.Clamp(panelWidth - 236f, 138f, 168f) : 172f, segW = (width - 8f) / 3f;
            Stretch(modeSwitcherRoot, new Vector2(0, 1), new Vector2(0, 1), new Vector2(left, -35), new Vector2(left + width, -9));
            Stretch((RectTransform)modeTerminalButton.transform, Vector2.zero, new Vector2(0, 1), new Vector2(2f, 2f), new Vector2(2f + segW, -2f));
            Stretch((RectTransform)modeQuickButton.transform, Vector2.zero, new Vector2(0, 1), new Vector2(4f + segW, 2f), new Vector2(4f + segW * 2f, -2f));
            Stretch((RectTransform)modeCommandsButton.transform, Vector2.zero, new Vector2(0, 1), new Vector2(6f + segW * 2f, 2f), new Vector2(6f + segW * 3f, -2f));
        }

        private void RefreshModeSwitcher()
        {
            ApplySegmentVisual(modeTerminalButton, viewMode == ConsoleViewMode.Terminal);
            ApplySegmentVisual(modeQuickButton, viewMode == ConsoleViewMode.Quick);
            ApplySegmentVisual(modeCommandsButton, viewMode == ConsoleViewMode.Commands);
        }

        private static void ApplySegmentVisual(Button btn, bool active)
        {
            if (!btn) return;
            ApplyFlatButtonTint(btn, active ? ActivePillColor : GhostButtonColor, active ? HoverTintColor : new Color(.20f, .22f, .29f, .44f), PressTintColor);
            var lbl = btn.GetComponentInChildren<Text>(true);
            if (lbl) { lbl.color = active ? Color.white : MutedColor; lbl.fontStyle = active ? FontStyle.Bold : FontStyle.Normal; }
        }

        private void ApplyViewModePresentation(bool forceRefresh)
        {
            if (!view || !panel) return;
            ClearActionHint(); RefreshModeSwitcher();
            bool inTerminal = viewMode == ConsoleViewMode.Terminal;
            SetTerminalWidgetsVisible(inTerminal);
            if (!inTerminal) EnsureVisualStatusBar();
            if (viewMode == ConsoleViewMode.Quick) EnsureQuickPanel();
            else if (viewMode == ConsoleViewMode.Commands) EnsureCommandsPanel();

            if (visualStatusBar) visualStatusBar.gameObject.SetActive(!inTerminal);
            if (quickPanelRoot) quickPanelRoot.gameObject.SetActive(viewMode == ConsoleViewMode.Quick);
            if (commandsPanelRoot) commandsPanelRoot.gameObject.SetActive(viewMode == ConsoleViewMode.Commands);
            LayoutToolbar(panel.sizeDelta.x, panel.sizeDelta.y);

            if (inTerminal) { ResetVisualFormAsyncState(); UpdatePinnedBarVisibility(); UpdateTopScrollOffsets(); UpdateHintLayout(); renderedRevision = -1; return; }
            if (forceRefresh) ResetVisualFormAsyncState();
            RefreshVisualStatusBar(); LayoutVisualViews(panel.sizeDelta.x, panel.sizeDelta.y);
            if (viewMode == ConsoleViewMode.Quick && (forceRefresh || renderedQuickRevision != GetQuickRevision())) RebuildQuickPanel();
            else if (viewMode == ConsoleViewMode.Commands && (forceRefresh || renderedCatalogRevision != (host?.Registry?.Revision ?? -1))) RebuildCommandsCatalog();
        }

        private void SetTerminalWidgetsVisible(bool visible)
        {
            if (promptLabel) promptLabel.gameObject.SetActive(visible);
            if (input) input.gameObject.SetActive(visible);
            if (runButton) runButton.gameObject.SetActive(visible);
            if (cancelButton) cancelButton.gameObject.SetActive(visible);
            if (keyboardHint) keyboardHint.gameObject.SetActive(visible && !usingTouchLayout);
            if (visible) return;
            if (scroll) scroll.gameObject.SetActive(false);
            if (pinnedBar) pinnedBar.gameObject.SetActive(false);
            if (searchRow) searchRow.gameObject.SetActive(false);
            if (completions) completions.gameObject.SetActive(false);
            commandHint?.Show(null);
        }

        private long GetQuickRevision() => ((host ? host.QuickPanels.Revision : 0) << 20) ^ (host?.Registry?.Revision ?? 0) ^ pinnedEntries.Count;

        private void PumpVisualModeState()
        {
            if (!host || host.Session == null) return;
            if (viewMode == ConsoleViewMode.Quick && quickPanelRoot && renderedQuickRevision != GetQuickRevision()) RebuildQuickPanel();
            else if (viewMode == ConsoleViewMode.Commands && commandsPanelRoot && renderedCatalogRevision != host.Registry.Revision) RebuildCommandsCatalog();

            for (int i = pendingParamCompletions.Count - 1; i >= 0; i--)
            {
                var p = pendingParamCompletions[i];
                if (p.Generation != visualFormGeneration) { pendingParamCompletions.RemoveAt(i); continue; }
                if (!p.Task.IsCompleted) continue;
                pendingParamCompletions.RemoveAt(i);
                try { var r = p.Task.GetAwaiter().GetResult(); if (r?.Items != null && p.Field.CandidateContainer) { p.Field.AllCandidates.Clear(); p.Field.AllCandidates.AddRange(r.Items); RenderParameterCandidateChips(p.Field); } }
                catch (Exception) { }
            }
        }

        private void ResetVisualFormAsyncState()
        {
            visualFormGeneration++; pendingParamCompletions.Clear();
            var cts = visualCompletionCts; visualCompletionCts = null;
            if (cts != null) { try { cts.Cancel(); } catch (Exception) { } finally { cts.Dispose(); } }
        }

        private void ReleaseVisualViewReferences()
        {
            ResetVisualFormAsyncState(); quickDynamicSections.Clear();
            visualStatusBar = quickPanelRoot = quickSidebarRoot = quickSidebarDivider = quickTabListContent = quickBodyRoot = quickBodyContent = null;
            commandsPanelRoot = commandGroupColumn = commandGroupDivider = commandGroupListContent = commandListColumn = commandListDivider = commandListContent = commandDetailColumn = commandDetailContent = null;
            quickTabScroll = quickBodyScroll = commandGroupScroll = commandListScroll = commandDetailScroll = null;
            visualStatusDot = null; visualStatusCommandLabel = visualStatusResultLabel = commandMatchCountLabel = null;
            visualStatusCommandHint = visualStatusResultHint = null;
            commandSearchInput = null; commandSearchClearButton = null; renderedQuickRevision = renderedCatalogRevision = -1; renderedCommandListWidth = -1f;
        }

        private void EnsureVisualStatusBar()
        {
            if (visualStatusBar) return;
            visualStatusBar = Rect("VisualStatusBar", panel);
            Stretch(visualStatusBar, Vector2.zero, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-1, 37));
            var tl = Rect("TopDivider", visualStatusBar); Stretch(tl, new Vector2(0, 1), Vector2.one, new Vector2(0, -1), Vector2.zero);
            var tlImg = tl.gameObject.AddComponent<Image>(); tlImg.color = DividerColor; tlImg.raycastTarget = false;

            var dotRect = Rect("AccentBar", visualStatusBar); Stretch(dotRect, new Vector2(0, .5f), new Vector2(0, .5f), new Vector2(16, -3), new Vector2(22, 3));
            visualStatusDot = Surface(dotRect, AccentColor, 3); visualStatusDot.raycastTarget = false;
            visualStatusCommandLabel = AddChrome(visualStatusBar, "LastCommand", "就绪", 11, TextColor, Vector2.zero, new Vector2(.28f, 1), new Vector2(30, 6), new Vector2(-6, -6));
            visualStatusCommandLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            visualStatusCommandLabel.gameObject.AddComponent<RectMask2D>();
            visualStatusCommandLabel.raycastTarget = true;
            visualStatusCommandHint = Hint(visualStatusCommandLabel.gameObject, "就绪");
            visualStatusResultLabel = AddChrome(visualStatusBar, "LastResult", string.Empty, 11, MutedColor, new Vector2(.28f, 0), Vector2.one, new Vector2(8, 8), new Vector2(-78, -8));
            visualStatusResultLabel.raycastTarget = true;
            visualStatusResultHint = Hint(visualStatusResultLabel.gameObject, string.Empty);

            MakeGhostIconButton(visualStatusBar, "CopyLastCmd", ConsoleGlyph.Copy, "复制最近执行的命令行",
                new Vector2(1, .5f), new Vector2(-68, -13), new Vector2(-42, 13), () =>
                {
                    if (string.IsNullOrEmpty(lastExecutedCommandLine)) { ShowToast("尚未执行命令"); return; }
                    CopyText(lastExecutedCommandLine); ShowToast("已复制命令行");
                });
            MakeGhostIconButton(visualStatusBar, "OpenLogs", ConsoleGlyph.Terminal, "切换到终端查看完整日志",
                new Vector2(1, .5f), new Vector2(-38, -13), new Vector2(-12, 13), () => SetViewMode(ConsoleViewMode.Terminal));
            RefreshVisualStatusBar();
        }

        private void RefreshVisualStatusBar()
        {
            if (!visualStatusBar || !visualStatusCommandLabel || !visualStatusResultLabel) return;
            if (!hasLastExecution)
            {
                visualStatusDot.color = AccentColor;
                visualStatusCommandLabel.text = "就绪";
                visualStatusResultLabel.text = string.Empty;
                visualStatusResultLabel.color = MutedColor;
                if (visualStatusCommandHint) visualStatusCommandHint.Message = "就绪 · 操作同步写入终端会话";
                if (visualStatusResultHint) visualStatusResultHint.Message = string.Empty;
                return;
            }
            string fullCmd = "> " + lastExecutedCommandLine;
            string fullRes = string.IsNullOrEmpty(lastExecutedSummary) ? "已完成" : lastExecutedSummary.Replace('\r', ' ').Replace('\n', ' ').Trim();
            float cmdMaxPx = Mathf.Max(90f, (panel ? panel.sizeDelta.x : preferredSize.x) * 0.28f - 40f);
            visualStatusCommandLabel.text = ConsoleVisualCatalogHelper.EllipsizeEnd(fullCmd, Mathf.Max(12, Mathf.FloorToInt(cmdMaxPx / 6.2f)));
            visualStatusResultLabel.text = fullRes;
            if (visualStatusCommandHint) visualStatusCommandHint.Message = fullCmd;
            if (visualStatusResultHint) visualStatusResultHint.Message = fullRes;
            var a = lastExecutedStatus == ConsoleResultStatus.Succeeded ? ConsoleQuickItemAccent.Success
                : (lastExecutedStatus == ConsoleResultStatus.Started || lastExecutedStatus == ConsoleResultStatus.Unconfirmed) ? ConsoleQuickItemAccent.Warning : ConsoleQuickItemAccent.Danger;
            visualStatusDot.color = SemanticColor(a, true); visualStatusResultLabel.color = SemanticColor(a, false);
        }

        private void LayoutVisualViews(float pw, float ph)
        {
            bool showStatus = ph >= 240f;
            if (visualStatusBar && visualStatusBar.gameObject.activeSelf != showStatus) visualStatusBar.gameObject.SetActive(showStatus);
            float bottom = showStatus ? 37f : 1f;
            if (quickPanelRoot) LayoutQuickPanel(pw, bottom);
            if (commandsPanelRoot) LayoutCommandsPanel(pw, bottom);
        }

        private void LayoutQuickPanel(float pw, float bottom)
        {
            Stretch(quickPanelRoot, Vector2.zero, Vector2.one, new Vector2(1, bottom), new Vector2(-1, -44f));
            float sideW = pw < 640f ? 116f : 148f;
            if (quickSidebarRoot) Stretch(quickSidebarRoot, Vector2.zero, new Vector2(0, 1), Vector2.zero, new Vector2(sideW, 0));
            if (quickSidebarDivider) Stretch(quickSidebarDivider, Vector2.zero, new Vector2(0, 1), new Vector2(sideW, 0), new Vector2(sideW + 1f, 0));
            if (quickBodyRoot) Stretch(quickBodyRoot, Vector2.zero, Vector2.one, new Vector2(sideW + 1f, 0), Vector2.zero);
            bool wide = (pw - sideW - 48f) >= 440f;
            if (wide != quickWideCards) { quickWideCards = wide; if (viewMode == ConsoleViewMode.Quick && quickPanelRoot.gameObject.activeSelf) RebuildQuickBodyOnly(); }
        }

        private void LayoutCommandsPanel(float pw, float bottom)
        {
            Stretch(commandsPanelRoot, Vector2.zero, Vector2.one, new Vector2(1, bottom), new Vector2(-1, -44f));
            bool showGroups = pw >= 700f, changed = showGroups != commandsShowGroups;
            commandsShowGroups = showGroups;
            float groupW = showGroups ? 128f : 0f, listLeft = showGroups ? groupW + 1f : 0f, listW = Mathf.Clamp((pw - listLeft - 24f) * 0.32f, 200f, 256f);
            bool listWChanged = renderedCommandListWidth >= 0f && Mathf.Abs(listW - renderedCommandListWidth) >= 12f;
            currentCommandListWidth = listW;
            if (commandGroupColumn) { commandGroupColumn.gameObject.SetActive(showGroups); if (showGroups) Stretch(commandGroupColumn, Vector2.zero, new Vector2(0, 1), Vector2.zero, new Vector2(groupW, -43)); }
            if (commandGroupDivider) { commandGroupDivider.gameObject.SetActive(showGroups); if (showGroups) Stretch(commandGroupDivider, Vector2.zero, new Vector2(0, 1), new Vector2(groupW, 0), new Vector2(groupW + 1f, -43)); }
            if (commandListColumn) Stretch(commandListColumn, Vector2.zero, new Vector2(0, 1), new Vector2(listLeft, 0), new Vector2(listLeft + listW, -43));
            if (commandListDivider) Stretch(commandListDivider, Vector2.zero, new Vector2(0, 1), new Vector2(listLeft + listW, 0), new Vector2(listLeft + listW + 1f, -43));
            if (commandDetailColumn) Stretch(commandDetailColumn, Vector2.zero, Vector2.one, new Vector2(listLeft + listW + 1f, 0), new Vector2(0, -43));
            if ((changed || listWChanged) && viewMode == ConsoleViewMode.Commands && commandsPanelRoot.gameObject.activeSelf) RebuildCommandsCatalog(resetScroll: changed);
        }

        // ───────────────────────────── Quick Panel ─────────────────────────────

        private void EnsureQuickPanel()
        {
            if (quickPanelRoot) return;
            quickPanelRoot = Rect("QuickPanel", panel); Stretch(quickPanelRoot, Vector2.zero, Vector2.one, new Vector2(1, 37), new Vector2(-1, -44));
            quickSidebarRoot = Rect("QuickSidebar", quickPanelRoot); Stretch(quickSidebarRoot, Vector2.zero, new Vector2(0, 1), Vector2.zero, new Vector2(148, 0));
            var sb = quickSidebarRoot.gameObject.AddComponent<Image>(); sb.color = SidebarTintColor; sb.raycastTarget = false;
            quickSidebarDivider = AddVerticalHairline(quickPanelRoot, "SidebarDivider", 148f, 0f);
            quickTabScroll = MakeScroll(quickSidebarRoot, "TabScroll", new Vector2(8, 38), new Vector2(-6, -12), 3f, 0, 0, out quickTabListContent);
            var refreshBtn = MakeFlatIconTextButton(quickSidebarRoot, "QuickRefresh", ConsoleGlyph.Refresh, "刷新", MutedColor, 11, () =>
            {
                if (quickDynamicSections.Count > 0) RefreshActiveQuickTabDynamicItems(); else RebuildQuickPanel();
                ShowToast("已刷新状态");
            });
            Stretch((RectTransform)refreshBtn.transform, Vector2.zero, new Vector2(1, 0), new Vector2(10, 8), new Vector2(-10, 32));
            Hint(refreshBtn.gameObject, "刷新当前实时状态与动态项");
            quickBodyRoot = Rect("QuickBody", quickPanelRoot); Stretch(quickBodyRoot, Vector2.zero, Vector2.one, new Vector2(149, 0), Vector2.zero);
            quickBodyScroll = MakeScroll(quickBodyRoot, "BodyScroll", Vector2.zero, Vector2.zero, 18f, 24, 18, out quickBodyContent);
        }

        private IReadOnlyList<ConsoleQuickTab> ResolveEffectiveQuickTabs()
        {
            var registered = host ? host.QuickPanels.GetTabs() : Array.Empty<ConsoleQuickTab>();
            if (registered.Count > 0) return registered;
            var secs = new List<ConsoleQuickSection>();
            if (pinnedEntries.Count > 0)
                secs.Add(new ConsoleQuickSection("fallback.pins", "已收藏命令", null, 0, new[] { ConsoleQuickItem.PresetStrip(null,
                    pinnedEntries.Select(p => new ConsoleQuickPreset("★ " + p.DisplayLabel, p.Command, ConsoleQuickItemAccent.Primary, tooltip: p.Command))) }));
            secs.Add(new ConsoleQuickSection("fallback.system", "系统命令", null, 10, new[]
            {
                ConsoleQuickItem.Action("全部命令 (ze-help)", "ze-help", "列出当前可用命令", null, ConsoleQuickItemAccent.Primary),
                ConsoleQuickItem.Action("会话诊断 (ze-session)", "ze-session", "查看会话与模块信息"),
                ConsoleQuickItem.Action("只读快照 (ze-snapshot)", "ze-snapshot", "输出当前快照", null, ConsoleQuickItemAccent.Success)
            }));
            return new[] { new ConsoleQuickTab("default.quick", "常用快捷", 0, null, secs) };
        }

        private void RebuildQuickPanel()
        {
            if (!quickPanelRoot || !quickTabListContent) return;
            renderedQuickRevision = GetQuickRevision();
            var tabs = ResolveEffectiveQuickTabs();
            if (tabs.Count > 0 && !tabs.Any(t => string.Equals(t.Id, selectedQuickTabId, StringComparison.Ordinal))) selectedQuickTabId = tabs[0].Id;

            ClearChildren(quickTabListContent);
            for (int i = 0; i < tabs.Count; i++)
            {
                var tab = tabs[i]; string id = tab.Id; bool active = string.Equals(id, selectedQuickTabId, StringComparison.Ordinal);
                var row = MakeNavRow(quickTabListContent, "QuickTab_" + id, active, 32f, () => { if (selectedQuickTabId != id) { ClearActionHint(); selectedQuickTabId = id; RebuildQuickPanel(); } }, hasTick: true);
                AddChrome(row, "Label", tab.Title, 12, active ? Color.white : SecondaryTextColor, Vector2.zero, Vector2.one, new Vector2(12, 0), new Vector2(-8, 0), bold: active);
                if (!string.IsNullOrEmpty(tab.Description)) Hint(row.gameObject, tab.Description);
            }
            RebuildQuickBodyOnly();
            Canvas.ForceUpdateCanvases(); LayoutRebuilder.ForceRebuildLayoutImmediate(quickTabListContent);
            if (quickTabScroll) quickTabScroll.verticalNormalizedPosition = 1f;
        }

        private void RefreshActiveQuickTabDynamicItems()
        {
            if (viewMode != ConsoleViewMode.Quick || !quickPanelRoot || !quickPanelRoot.gameObject.activeSelf || !host || host.Session == null || quickDynamicSections.Count == 0) return;
            var caller = host.CreateCaller(); var all = host.Session.GetCommands(caller);
            for (int i = 0; i < quickDynamicSections.Count; i++)
            {
                var d = quickDynamicSections[i]; if (!d.Container) continue;
                ClearChildren(d.Container); PopulateQuickSectionItems(d.Container, d.Section.ResolveDynamicItems(caller), all, d.InnerWidth);
            }
            Canvas.ForceUpdateCanvases(); if (quickBodyContent) LayoutRebuilder.ForceRebuildLayoutImmediate(quickBodyContent);
        }

        private void RebuildQuickBodyOnly()
        {
            if (!quickBodyContent || !host || host.Session == null) return;
            ResetVisualFormAsyncState(); quickDynamicSections.Clear(); ClearChildren(quickBodyContent);
            var tabs = ResolveEffectiveQuickTabs();
            var activeTab = tabs.FirstOrDefault(t => string.Equals(t.Id, selectedQuickTabId, StringComparison.Ordinal)) ?? (tabs.Count > 0 ? tabs[0] : null);
            if (activeTab == null) return;

            var caller = host.CreateCaller(); var all = host.Session.GetCommands(caller);
            float bw = Mathf.Max(320f, (panel ? panel.sizeDelta.x : preferredSize.x) - (quickSidebarRoot ? quickSidebarRoot.rect.width : 148f) - 56f);
            for (int s = 0; s < activeTab.Sections.Count; s++)
            {
                var sec = activeTab.Sections[s];
                var grp = MakeVStack(quickBodyContent, "Section_" + sec.Id, 8f, 0, 0);
                var title = Chrome("Title", grp, sec.Title, 11); title.fontStyle = FontStyle.Bold; title.color = MutedColor; SetLayout(title, h: 16f);
                AddHorizontalHairline(grp, "Divider", SubtleHairlineColor);
                if (sec.StaticItems.Count > 0 || sec.DynamicItemsProvider == null)
                {
                    var staticRect = MakeVStack(grp, "StaticItems", 8f, 0, 0);
                    PopulateQuickSectionItems(staticRect, sec.StaticItems, all, bw);
                }
                if (sec.DynamicItemsProvider != null)
                {
                    var dynRect = MakeVStack(grp, "DynamicItems", 8f, 0, 0);
                    PopulateQuickSectionItems(dynRect, sec.ResolveDynamicItems(caller), all, bw);
                    quickDynamicSections.Add(new DynamicSectionBinding { Section = sec, Container = dynRect, InnerWidth = bw });
                }
            }
            Canvas.ForceUpdateCanvases(); LayoutRebuilder.ForceRebuildLayoutImmediate(quickBodyContent);
            if (quickBodyScroll) quickBodyScroll.verticalNormalizedPosition = 1f;
        }

        private void PopulateQuickSectionItems(RectTransform parent, IReadOnlyList<ConsoleQuickItem> items, ConsoleCommand[] all, float width)
        {
            if (items == null || items.Count == 0) { var e = Chrome("Empty", parent, "当前暂无可用项", 12); e.color = MutedColor; SetLayout(e, h: 20f); return; }
            for (int i = 0; i < items.Count;)
            {
                if (items[i].Kind == ConsoleQuickItemKind.Action)
                {
                    var batch = new List<ConsoleQuickItem>();
                    while (i < items.Count && items[i].Kind == ConsoleQuickItemKind.Action) batch.Add(items[i++]);
                    BuildQuickActionGrid(parent, batch, quickWideCards ? 2 : 1);
                    continue;
                }
                var item = items[i++];
                if (item.Kind == ConsoleQuickItemKind.LiveReadout) BuildQuickReadout(parent, item);
                else if (item.Kind == ConsoleQuickItemKind.PresetStrip) { if (!string.IsNullOrEmpty(item.Label)) { var l = Chrome("StripLabel", parent, item.Label, 11); l.color = SecondaryTextColor; SetLayout(l, h: 16f); } BuildPresetChips(parent, item.Presets, width); }
                else if (item.Kind == ConsoleQuickItemKind.CommandForm) BuildQuickInlineForm(parent, item, all, width);
            }
        }

        private void BuildQuickReadout(RectTransform parent, ConsoleQuickItem item)
        {
            var box = Rect("Readout", parent); Surface(box, FlatFormBgColor, 5).raycastTarget = false;
            var hl = box.gameObject.AddComponent<HorizontalLayoutGroup>();
            hl.padding = new RectOffset(10, 12, 6, 6); hl.spacing = 8f; hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = hl.childControlHeight = true; hl.childForceExpandWidth = hl.childForceExpandHeight = false;
            box.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var slot = Rect("DotSlot", box); SetLayout(slot, w: 6f, h: 18f, minW: 6f, minH: 18f);
            var dot = Rect("Dot", slot); Stretch(dot, new Vector2(0, .5f), new Vector2(0, .5f), new Vector2(0, -3), new Vector2(6, 3));
            Surface(dot, SemanticColor(item.Accent, true), 3).raycastTarget = false;

            if (!string.IsNullOrEmpty(item.Label))
            {
                var lbl = Chrome("Label", box, item.Label, 11); lbl.color = SecondaryTextColor; lbl.horizontalOverflow = HorizontalWrapMode.Overflow;
                float lw = Mathf.Clamp(EstimateTextPixels(item.Label, 11) * 1.15f + 8f, 52f, 108f);
                SetLayout(lbl, w: lw, h: 18f, minW: lw, minH: 18f);
            }
            var val = Text("Value", box, item.Description); val.fontSize = 11; val.color = TextColor; val.alignment = TextAnchor.MiddleLeft;
            SetLayout(val, flexW: 1f, minH: 18f);
        }

        private void BuildQuickActionGrid(RectTransform parent, List<ConsoleQuickItem> actions, int cols)
        {
            for (int r = 0; r < actions.Count; r += cols)
            {
                var row = MakeHRow(parent, "ActionRow", 36f, 10f, expandWidth: true);
                for (int c = 0; c < cols; c++)
                {
                    if (r + c >= actions.Count) { SetLayout(Rect("Spacer", row), flexW: 1f); continue; }
                    BuildQuickActionTile(row, actions[r + c]);
                }
            }
        }

        private void BuildQuickActionTile(RectTransform parent, ConsoleQuickItem item)
        {
            var tile = Rect("QuickAction_" + item.Label, parent); SetLayout(tile, flexW: 1f);
            var btn = tile.gameObject.AddComponent<Button>(); btn.targetGraphic = Surface(tile, Color.white, 5); btn.interactable = item.Enabled;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            ApplyFlatButtonTint(btn, item.Enabled ? SurfaceColor : FlatTileDisabledColor, HoverTintColor, PressTintColor);
            string cmd = item.CommandLine; btn.onClick.AddListener(() => _ = TryInteractiveSubmit(cmd, clearDraft: false));
            Hint(tile.gameObject, !item.Enabled ? (string.IsNullOrEmpty(item.DisabledReason) ? "当前不可用" : item.DisabledReason) : string.IsNullOrEmpty(item.Description) ? cmd : item.Description + " · " + cmd);

            var dot = Rect("Dot", tile); Stretch(dot, new Vector2(0, .5f), new Vector2(0, .5f), new Vector2(12, -3), new Vector2(18, 3));
            Surface(dot, item.Enabled ? SemanticColor(item.Accent, true) : MutedColor, 3).raycastTarget = false;

            float bw = string.IsNullOrEmpty(item.Badge) ? 0f : Mathf.Clamp(EstimateTextPixels(item.Badge, 10) + 14f, 44f, 118f);
            AddChrome(tile, "Title", item.Label, 12, item.Enabled ? TextColor : MutedColor, Vector2.zero, Vector2.one, new Vector2(26, 0), new Vector2(-(12f + bw), 0));
            if (bw > 0f)
                AddChrome(tile, "BadgeText", item.Badge, 10, string.Equals(item.Badge, "运行中", StringComparison.Ordinal) ? AccentColor : MutedColor,
                    new Vector2(1, 0), Vector2.one, new Vector2(-(12f + bw), 0), new Vector2(-12, 0), TextAnchor.MiddleRight);
        }

        private void BuildPresetChips(RectTransform parent, IReadOnlyList<ConsoleQuickPreset> presets, float maxWidth)
        {
            if (presets == null || presets.Count == 0) return;
            BuildChipFlow(parent, "ChipRow", presets.Count, maxWidth, 27f, 7f,
                i => Mathf.Clamp(EstimateTextPixels(presets[i].Label, 11) + 22f, 52f, Mathf.Min(210f, maxWidth)),
                (row, i, w) =>
                {
                    var p = presets[i]; string cmd = p.CommandLine;
                    var btn = MakeVisualButton(row, "Preset_" + i, p.Label, p.IsActive ? ChipActiveBgColor : SurfaceColor, p.IsActive ? Color.white : SemanticColor(p.Accent, false), 11, () => _ = TryInteractiveSubmit(cmd, clearDraft: false));
                    SetLayout(btn, w: w, h: 27f); Hint(btn.gameObject, string.IsNullOrEmpty(p.Tooltip) ? cmd : p.Tooltip + " · " + cmd);
                });
        }

        private void BuildQuickInlineForm(RectTransform parent, ConsoleQuickItem item, ConsoleCommand[] all, float width)
        {
            var matched = FindCommandForForm(all, item.CommandName, item.InitialArguments?.Count ?? 0);
            var box = MakeVStack(parent, "InlineForm_" + item.CommandName, 7f, 14, 12, FlatFormBgColor);
            var head = Rect("FormHead", box); SetLayout(head, h: 18f);
            AddChrome(head, "Label", item.Label, 12, TextColor, Vector2.zero, new Vector2(.55f, 1), Vector2.zero, Vector2.zero, bold: true);
            AddChrome(head, "CmdName", item.CommandName, 11, MutedColor, new Vector2(.45f, 0), Vector2.one, Vector2.zero, Vector2.zero, TextAnchor.MiddleRight);
            if (matched == null) { var m = Chrome("Missing", box, "未注册命令：" + item.CommandName, 11); m.color = SemanticColor(ConsoleQuickItemAccent.Danger, false); SetLayout(m, h: 18f); return; }
            BuildSharedParameterForm(box, matched, item.InitialArguments, item.SubmitLabel, compact: true, showPinButton: false);
        }

        private static ConsoleCommand FindCommandForForm(ConsoleCommand[] cmds, string nameOrId, int argHint)
        {
            if (cmds == null || string.IsNullOrWhiteSpace(nameOrId)) return null;
            ConsoleCommand best = null;
            for (int i = 0; i < cmds.Length; i++)
            {
                var c = cmds[i]; if (c == null) continue;
                if (string.Equals(c.Id, nameOrId, StringComparison.OrdinalIgnoreCase)) return c;
                if (!string.Equals(c.Name, nameOrId, StringComparison.OrdinalIgnoreCase)) continue;
                if (best == null || (argHint > 0 ? Math.Abs(c.Parameters.Count - argHint) < Math.Abs(best.Parameters.Count - argHint) : c.Parameters.Count > best.Parameters.Count)) best = c;
            }
            return best;
        }

        // ───────────────────────────── Commands Browser ─────────────────────────────

        private void EnsureCommandsPanel()
        {
            if (commandsPanelRoot) return;
            commandsPanelRoot = Rect("CommandsPanel", panel); Stretch(commandsPanelRoot, Vector2.zero, Vector2.one, new Vector2(1, 37), new Vector2(-1, -44));
            var bar = Rect("SearchBar", commandsPanelRoot); Stretch(bar, new Vector2(0, 1), Vector2.one, new Vector2(0, -42), Vector2.zero);
            commandSearchInput = MakeInput(bar, "CommandSearch", "搜索命令、说明或分类…", 12, 128);
            commandSearchInput.ShouldSwallowKeyEvent = ShouldSwallowVisualFieldEvent;
            Stretch(commandSearchInput.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(14, 7), new Vector2(-100, -7));
            commandSearchInput.SetTextWithoutNotify(commandSearchQuery);
            commandSearchInput.onValueChanged.AddListener(q => { commandSearchQuery = q ?? string.Empty; RebuildCommandsCatalog(); });

            commandSearchClearButton = MakeGhostIconButton(bar, "ClearCmdSearch", ConsoleGlyph.Close, "清空搜索",
                new Vector2(1, .5f), new Vector2(-94, -13), new Vector2(-68, 13), () => { commandSearchInput.text = string.Empty; commandSearchInput.Select(); commandSearchInput.ActivateInputField(); });
            commandMatchCountLabel = AddChrome(bar, "MatchCount", "0 条", 11, MutedColor, new Vector2(1, 0), Vector2.one, new Vector2(-64, 0), new Vector2(-14, 0), TextAnchor.MiddleRight);
            var sep = Rect("SearchDivider", commandsPanelRoot); Stretch(sep, new Vector2(0, 1), Vector2.one, new Vector2(0, -43), new Vector2(0, -42));
            var sImg = sep.gameObject.AddComponent<Image>(); sImg.color = DividerColor; sImg.raycastTarget = false;

            commandGroupColumn = Rect("GroupColumn", commandsPanelRoot); Stretch(commandGroupColumn, Vector2.zero, new Vector2(0, 1), Vector2.zero, new Vector2(128, -43));
            var gt = commandGroupColumn.gameObject.AddComponent<Image>(); gt.color = SidebarTintColor; gt.raycastTarget = false;
            commandGroupScroll = MakeScroll(commandGroupColumn, "GroupScroll", new Vector2(6, 6), new Vector2(-4, -6), 2f, 2, 2, out commandGroupListContent);
            commandGroupDivider = AddVerticalHairline(commandsPanelRoot, "GroupDivider", 128f, -43f);

            commandListColumn = Rect("CommandListColumn", commandsPanelRoot); Stretch(commandListColumn, Vector2.zero, new Vector2(0, 1), new Vector2(129, 0), new Vector2(357, -43));
            commandListScroll = MakeScroll(commandListColumn, "CommandScroll", new Vector2(6, 6), new Vector2(-4, -6), 2f, 2, 2, out commandListContent);
            commandListDivider = AddVerticalHairline(commandsPanelRoot, "ListDivider", 357f, -43f);

            commandDetailColumn = Rect("CommandDetailColumn", commandsPanelRoot); Stretch(commandDetailColumn, Vector2.zero, Vector2.one, new Vector2(358, 0), new Vector2(0, -43));
            commandDetailScroll = MakeScroll(commandDetailColumn, "DetailScroll", Vector2.zero, Vector2.zero, 6f, 20, 12, out commandDetailContent);
        }

        private void RebuildCommandsCatalog(bool resetScroll = true)
        {
            if (!commandsPanelRoot || !host || host.Session == null) return;
            renderedCatalogRevision = host.Registry.Revision;
            renderedCommandListWidth = currentCommandListWidth;
            if (commandSearchClearButton) commandSearchClearButton.interactable = !string.IsNullOrEmpty(commandSearchQuery);

            var groups = ConsoleVisualCatalogHelper.FilterAndGroup(host.Session.GetCommands(host.CreateCaller()), commandSearchQuery);
            int total = groups.Sum(g => g.Commands.Count);
            if (commandMatchCountLabel) commandMatchCountLabel.text = total + " 条";
            if (!string.IsNullOrEmpty(selectedCommandGroupKey) && !groups.Any(g => string.Equals(g.Key, selectedCommandGroupKey, StringComparison.OrdinalIgnoreCase))) selectedCommandGroupKey = string.Empty;

            ClearChildren(commandGroupListContent);
            AddCommandGroupRow("", "全部", total);
            for (int g = 0; g < groups.Count; g++) AddCommandGroupRow(groups[g].Key, groups[g].DisplayName, groups[g].Commands.Count);

            var visible = groups.Where(g => !commandsShowGroups || string.IsNullOrEmpty(selectedCommandGroupKey) || string.Equals(g.Key, selectedCommandGroupKey, StringComparison.OrdinalIgnoreCase))
                .SelectMany(g => g.Commands).ToList();
            selectedCommandId = visible.Count == 0 ? string.Empty : (visible.Any(c => c.Id == selectedCommandId) ? selectedCommandId : visible[0].Id);
            ClearChildren(commandListContent);
            for (int i = 0; i < visible.Count; i++) AddCommandListRow(visible[i]);

            RebuildSelectedCommandDetail(visible.FirstOrDefault(c => c.Id == selectedCommandId));
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(commandGroupListContent); LayoutRebuilder.ForceRebuildLayoutImmediate(commandListContent);
            if (resetScroll) { if (commandGroupScroll) commandGroupScroll.verticalNormalizedPosition = 1f; if (commandListScroll) commandListScroll.verticalNormalizedPosition = 1f; }
        }

        private void AddCommandGroupRow(string key, string label, int count)
        {
            bool active = string.Equals(selectedCommandGroupKey, key, StringComparison.OrdinalIgnoreCase);
            var row = MakeNavRow(commandGroupListContent, "CmdGroup_" + (string.IsNullOrEmpty(key) ? "all" : key), active, 28f, () => { ClearActionHint(); selectedCommandGroupKey = key; RebuildCommandsCatalog(); });
            AddChrome(row, "Label", label, 11, active ? Color.white : SecondaryTextColor, Vector2.zero, Vector2.one, new Vector2(8, 0), new Vector2(-30, 0), bold: active);
            AddChrome(row, "Count", count.ToString(), 10, active ? AccentColor : MutedColor, new Vector2(1, 0), Vector2.one, new Vector2(-28, 0), new Vector2(-8, 0), TextAnchor.MiddleRight);
        }

        private void AddCommandListRow(ConsoleCommand cmd)
        {
            bool active = string.Equals(selectedCommandId, cmd.Id, StringComparison.Ordinal); string id = cmd.Id;
            var row = MakeNavRow(commandListContent, "CmdRow_" + id, active, 38f, () => { if (selectedCommandId != id) { ClearActionHint(); selectedCommandId = id; RebuildCommandsCatalog(false); } }, hasTick: true);
            bool hasParams = cmd.Parameters.Count > 0;
            float nameAvailPx = Mathf.Max(110f, currentCommandListWidth - (hasParams ? 58f : 26f));
            int nameMaxUnits = Mathf.Max(12, Mathf.FloorToInt(nameAvailPx / (12f * 0.58f)));
            string shownName = ConsoleVisualCatalogHelper.EllipsizeEnd(cmd.Name, nameMaxUnits);
            string rawDesc = string.IsNullOrWhiteSpace(cmd.Description) ? cmd.Signature : cmd.Description;
            float descAvailPx = Mathf.Max(130f, currentCommandListWidth - 26f);
            int descMaxUnits = Mathf.Max(16, Mathf.FloorToInt(descAvailPx / (10f * 0.58f)));
            string shownDesc = ConsoleVisualCatalogHelper.EllipsizeEnd(rawDesc, descMaxUnits);
            AddChrome(row, "Name", shownName, 12, active ? Color.white : TextColor, new Vector2(0, .48f), Vector2.one, new Vector2(10, 1), new Vector2(hasParams ? -38 : -8, -3), bold: active);
            AddChrome(row, "Args", hasParams ? cmd.Parameters.Count + "参" : "", 10, active ? AccentColor : MutedColor, new Vector2(1, .48f), Vector2.one, new Vector2(-36, 1), new Vector2(-8, -3), TextAnchor.MiddleRight);
            AddChrome(row, "Desc", shownDesc, 10, active ? SecondaryTextColor : MutedColor, Vector2.zero, new Vector2(1, .48f), new Vector2(10, 3), new Vector2(-8, 0));
            if (shownName != cmd.Name || shownDesc != rawDesc)
                Hint(row.gameObject, cmd.Name + (string.IsNullOrWhiteSpace(rawDesc) ? string.Empty : " · " + rawDesc));
        }

        private void RebuildSelectedCommandDetail(ConsoleCommand cmd)
        {
            if (!commandDetailContent) return;
            ResetVisualFormAsyncState(); ClearChildren(commandDetailContent);
            if (cmd == null) { var e = Chrome("EmptyDetail", commandDetailContent, "没有匹配的命令", 12); e.alignment = TextAnchor.MiddleCenter; e.color = MutedColor; SetLayout(e, h: 64f); return; }

            var head = MakeVStack(commandDetailContent, "DetailHeader", 3f, 0, 0);
            var top = Rect("TopRow", head); SetLayout(top, h: 22f);
            var title = AddChrome(top, "Title", cmd.Name, 15, Color.white, Vector2.zero, new Vector2(.76f, 1), Vector2.zero, Vector2.zero, bold: true);
            title.raycastTarget = true; Hint(title.gameObject, cmd.Signature);
            string tag = cmd.Effect == ConsoleCommandEffect.ReadOnly ? "只读" : cmd.Effect == ConsoleCommandEffect.MutatesSave ? "变更存档"
                : cmd.Effect == ConsoleCommandEffect.MutatesSession ? "变更会话" : ConsoleVisualCatalogHelper.GetGroupDisplayName(ConsoleVisualCatalogHelper.ResolveGroupKey(cmd));
            var badge = Rect("EffectBadge", top); Stretch(badge, new Vector2(.78f, .08f), new Vector2(1, .92f), Vector2.zero, Vector2.zero); Surface(badge, SurfaceColor, 4).raycastTarget = false;
            AddChrome(badge, "EffectText", tag, 10, AccentColor, Vector2.zero, Vector2.one, new Vector2(4, 0), new Vector2(-4, 0), TextAnchor.MiddleCenter);
            if (!string.IsNullOrWhiteSpace(cmd.Description)) { var d = Text("Desc", head, cmd.Description); d.fontSize = 11; d.color = SecondaryTextColor; SetLayout(d, minH: 15f); }

            AddHorizontalHairline(commandDetailContent, "HeaderDivider", SubtleHairlineColor);
            float width = Mathf.Max(260f, commandDetailColumn ? commandDetailColumn.rect.width - 50f : 440f);
            BuildSharedParameterForm(commandDetailContent, cmd, null, "执行命令", compact: false, showPinButton: true);
            if (cmd.Examples != null && cmd.Examples.Count > 0)
            {
                var presets = cmd.Examples.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => new ConsoleQuickPreset(x, x)).ToArray();
                if (presets.Length > 0)
                {
                    AddHorizontalHairline(commandDetailContent, "ExamplesDivider", SubtleHairlineColor);
                    var ex = Chrome("ExTitle", commandDetailContent, "一键示例", 11); ex.fontStyle = FontStyle.Bold; ex.color = MutedColor; SetLayout(ex, h: 15f);
                    BuildPresetChips(commandDetailContent, presets, width);
                }
            }
            Canvas.ForceUpdateCanvases(); LayoutRebuilder.ForceRebuildLayoutImmediate(commandDetailContent);
            if (commandDetailScroll) commandDetailScroll.verticalNormalizedPosition = 1f;
        }

        // ───────────────────────────── Auto Parameter Form ─────────────────────────────

        private void BuildSharedParameterForm(RectTransform parent, ConsoleCommand cmd, IReadOnlyList<string> initArgs, string submitLabel, bool compact, bool showPinButton)
        {
            var form = new ActiveVisualForm { Command = cmd };
            if (cmd.Parameters.Count == 0) { var n = Chrome("NoParams", parent, "无参数，可直接执行。", 12); n.color = MutedColor; SetLayout(n, h: 18f); }
            else
            {
                for (int i = 0; i < cmd.Parameters.Count;)
                {
                    if (IsXyzTriplet(cmd.Parameters, i)) { BuildTripletControl(parent, form, cmd.Parameters, i, initArgs, false); i += 3; continue; }
                    var p = cmd.Parameters[i];
                    BuildParameterField(parent, form, p, i, initArgs != null && i < initArgs.Count ? initArgs[i] : ConsoleVisualCatalogHelper.FormatDefaultValue(p), compact);
                    i++;
                }
            }
            BuildFormFooter(parent, form, cmd, submitLabel, showPinButton);
            QueueFormCompletions(form);
        }

        private void BuildFormFooter(RectTransform parent, ActiveVisualForm form, ConsoleCommand cmd, string submitLabel, bool showPinButton)
        {
            var pBox = Rect("CmdPreviewBox", parent); Surface(pBox, InputSurfaceColor, 5).raycastTarget = false; SetLayout(pBox, h: 24f);
            form.PreviewLabel = AddChrome(pBox, "PreviewText", "> " + cmd.Name, 11, SecondaryTextColor, Vector2.zero, Vector2.one, new Vector2(10, 0), new Vector2(-10, 0));
            form.RefreshPreview = () =>
            {
                bool ok = ConsoleVisualCatalogHelper.TryBuildCommandLine(cmd, ReadFormValues(form), out string line, out string err);
                form.PreviewLabel.text = ok ? "> " + line : "! " + err; form.PreviewLabel.color = ok ? SecondaryTextColor : SemanticColor(ConsoleQuickItemAccent.Warning, false);
            };
            form.RefreshPreview();

            var footer = MakeHRow(parent, "FormActions", 28f, 6f);
            Action<Action<string>> runIfValid = fn => { if (ConsoleVisualCatalogHelper.TryBuildCommandLine(cmd, ReadFormValues(form), out string line, out string err)) fn(line); else ShowToast(err); };
            var execBtn = MakeVisualButton(footer, "ExecuteForm", submitLabel, SelectedColor, Color.white, 12, () => runIfValid(l => _ = TryInteractiveSubmit(l, false)));
            SetLayout(execBtn, w: 88f);
            Hint(execBtn.gameObject, "执行当前配置命令");
            if (showPinButton)
            {
                var pinBtn = MakeVisualIconButton(footer, "PinForm", ConsoleGlyph.Pin, SurfaceColor, SecondaryTextColor, "收藏此命令到终端快捷栏", () => runIfValid(l => TogglePinCommand(l)));
                SetLayout(pinBtn, w: 28f);
            }
            var toTermBtn = MakeVisualIconButton(footer, "ToTerminal", ConsoleGlyph.Terminal, SurfaceColor, SecondaryTextColor, "填入终端命令行继续编辑", () =>
            {
                string line = ConsoleVisualCatalogHelper.TryBuildCommandLine(cmd, ReadFormValues(form), out string b, out _) ? b : cmd.Name;
                SetViewMode(ConsoleViewMode.Terminal);
                if (input) { input.text = line; input.caretPosition = observedCaret = line.Length; input.Select(); input.ActivateInputField(); }
            });
            SetLayout(toTermBtn, w: 28f);
            SetLayout(Rect("Spacer", footer), flexW: 1f);
        }

        private static bool IsXyzTriplet(IReadOnlyList<ConsoleParameter> ps, int i) =>
            i + 2 < ps.Count && ps[i].Name.Equals("x", StringComparison.OrdinalIgnoreCase) && ps[i + 1].Name.Equals("y", StringComparison.OrdinalIgnoreCase)
            && ps[i + 2].Name.Equals("z", StringComparison.OrdinalIgnoreCase) && IsNum(ps[i].ValueType) && IsNum(ps[i + 1].ValueType) && IsNum(ps[i + 2].ValueType);
        private static bool IsNum(Type t) { var u = Nullable.GetUnderlyingType(t) ?? t; return u == typeof(float) || u == typeof(double) || u == typeof(int); }

        private void BuildTripletControl(RectTransform parent, ActiveVisualForm form, IReadOnlyList<ConsoleParameter> ps, int start, IReadOnlyList<string> initArgs, bool isVec3)
        {
            if (!isVec3) { var h = Chrome("XyzLabel", parent, "坐标 (X / Y / Z) *", 11); h.color = SecondaryTextColor; SetLayout(h, h: 15f); }
            var row = MakeHRow(parent, isVec3 ? "Vec3Row" : "XyzRow", 25f, 8f, expandWidth: true);
            string[] axes = { "X", "Y", "Z" }; var fields = new ConsoleInputField[3];
            var vecParts = isVec3 && initArgs != null && initArgs.Count > 0 && !string.IsNullOrWhiteSpace(initArgs[0])
                ? initArgs[0].Trim().Trim('(', ')', '[', ']').Split(',') : null;
            for (int a = 0; a < 3; a++)
            {
                var cell = MakeHRow(row, "Axis_" + axes[a], 25f, 4f); cell.GetComponent<LayoutElement>().flexibleWidth = 1f;
                var ax = Chrome("AxisLbl", cell, axes[a], 11); ax.alignment = TextAnchor.MiddleCenter; ax.fontStyle = FontStyle.Bold;
                ax.color = a == 0 ? SemanticColor(ConsoleQuickItemAccent.Danger, true) : a == 1 ? SemanticColor(ConsoleQuickItemAccent.Success, true) : AccentColor;
                SetLayout(ax, w: 14f);
                int pIdx = isVec3 ? start : start + a;
                string init = isVec3
                    ? (vecParts != null && a < vecParts.Length && !string.IsNullOrWhiteSpace(vecParts[a]) ? vecParts[a].Trim() : "0")
                    : (initArgs != null && pIdx < initArgs.Count ? initArgs[pIdx] : (ps[pIdx].IsOptional ? ConsoleVisualCatalogHelper.FormatDefaultValue(ps[pIdx]) : "0"));
                var f = MakeInput(cell, isVec3 ? "Vec" + axes[a] : "Param_" + ps[pIdx].Name, "0", 12, 32);
                f.ShouldSwallowKeyEvent = ShouldSwallowVisualFieldEvent; f.SetTextWithoutNotify(init); SetLayout(f, flexW: 1f);
                f.onValueChanged.AddListener(_ => form.RefreshPreview?.Invoke()); fields[a] = f;
                if (!isVec3) form.Fields.Add(new ParameterFieldBinding { Index = pIdx, ReadValue = () => f ? f.text : string.Empty, WriteValue = v => { if (f) f.text = v ?? string.Empty; } });
            }
            if (isVec3) form.Fields.Add(new ParameterFieldBinding { Index = start, ReadValue = () => "(" + AxisVal(fields[0]) + "," + AxisVal(fields[1]) + "," + AxisVal(fields[2]) + ")", WriteValue = _ => { } });
        }
        private static string AxisVal(ConsoleInputField f) => f && !string.IsNullOrWhiteSpace(f.text) ? f.text.Trim() : "0";

        private void BuildParameterField(RectTransform parent, ActiveVisualForm form, ConsoleParameter p, int idx, string init, bool compact)
        {
            var box = MakeVStack(parent, "ParamField_" + p.Name, 3f, 0, 0);
            var lr = Rect("LabelRow", box); SetLayout(lr, h: 15f);
            AddChrome(lr, "Name", p.Name + (p.IsOptional ? "" : " *"), 11, p.IsOptional ? SecondaryTextColor : TextColor, Vector2.zero, new Vector2(.46f, 1), Vector2.zero, Vector2.zero, bold: true);
            string tag = ConsoleVisualCatalogHelper.FormatTypeName(p.ValueType);
            if (p.IsOptional) { string def = ConsoleVisualCatalogHelper.FormatDefaultValue(p); tag += string.IsNullOrEmpty(def) ? " · 可选" : " = " + def; }
            if (!compact && !string.IsNullOrWhiteSpace(p.Description)) tag = (p.Description.Length > 26 ? p.Description.Substring(0, 25) + "…" : p.Description) + " · " + tag;
            AddChrome(lr, "Type", tag, 10, MutedColor, new Vector2(.40f, 0), Vector2.one, Vector2.zero, Vector2.zero, TextAnchor.MiddleRight);

            if (ConsoleVisualCatalogHelper.IsBoolType(p.ValueType))
                BuildChoiceControl(box, form, idx, new[] { ("True", "开", "true"), ("False", "关", "false") }, string.Equals(init, "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false", 72f);
            else if (ConsoleVisualCatalogHelper.IsEnumType(p.ValueType, out var et))
            { var names = Enum.GetNames(et); BuildChoiceControl(box, form, idx, names.Select(n => ("Enum_" + n, n, n)).ToArray(), !string.IsNullOrEmpty(init) ? init : (names.Length > 0 ? names[0] : string.Empty), 0f); }
            else if (ConsoleVisualCatalogHelper.IsVector3Type(p.ValueType)) BuildTripletControl(box, form, form.Command.Parameters, idx, string.IsNullOrEmpty(init) ? null : new[] { init }, true);
            else BuildTextControl(box, form, p, idx, init);
        }

        private void BuildChoiceControl(RectTransform parent, ActiveVisualForm form, int idx, (string Name, string Label, string Value)[] options, string initial, float fixedW)
        {
            string sel = initial;
            var btns = new List<(string Val, Button Btn)>(options.Length);
            Action refresh = () =>
            {
                for (int i = 0; i < btns.Count; i++)
                {
                    bool on = string.Equals(btns[i].Val, sel, StringComparison.OrdinalIgnoreCase);
                    ApplyFlatButtonTint(btns[i].Btn, on ? ChipActiveBgColor : SurfaceColor, HoverTintColor, PressTintColor);
                    var t = btns[i].Btn.GetComponentInChildren<Text>(true); if (t) t.color = on ? Color.white : SecondaryTextColor;
                }
            };
            float maxW = ResolveCandidateRowWidth(parent);
            BuildChipFlow(parent, "ChoiceRow", options.Length, maxW, 25f, 6f,
                i => fixedW > 0f ? fixedW : Mathf.Clamp(EstimateTextPixels(options[i].Label, 11) + 22f, 58f, Mathf.Min(160f, maxW)),
                (row, i, w) =>
                {
                    var opt = options[i];
                    var b = MakeVisualButton(row, opt.Name, opt.Label, SurfaceColor, SecondaryTextColor, 11, () => { sel = opt.Value; refresh(); form.RefreshPreview?.Invoke(); });
                    SetLayout(b, w: w, h: 25f);
                    btns.Add((opt.Value, b));
                });
            refresh();
            form.Fields.Add(new ParameterFieldBinding { Index = idx, ReadValue = () => sel, WriteValue = v => { sel = v ?? string.Empty; refresh(); } });
        }

        private void BuildTextControl(RectTransform parent, ActiveVisualForm form, ConsoleParameter p, int idx, string init)
        {
            var field = MakeInput(parent, "ParamInput_" + p.Name, p.IsOptional ? ("默认：" + (string.IsNullOrEmpty(init) ? "空" : init)) : ("输入 " + p.Name + "…"), 12, 256);
            field.ShouldSwallowKeyEvent = ShouldSwallowVisualFieldEvent; field.SetTextWithoutNotify(init ?? string.Empty); SetLayout(field, h: 25f);
            var candHost = MakeVStack(parent, "Candidates_" + p.Name, 4f, 0, 0); candHost.gameObject.SetActive(false);
            var binding = new ParameterFieldBinding { Index = idx, CandidateContainer = candHost, ReadValue = () => field ? field.text : string.Empty, WriteValue = v => { if (field) { field.SetTextWithoutNotify(v ?? string.Empty); form.RefreshPreview?.Invoke(); } } };
            form.Fields.Add(binding);
            field.onValueChanged.AddListener(v => { binding.CurrentFilter = v ?? string.Empty; form.RefreshPreview?.Invoke(); if (binding.AllCandidates.Count > 0) RenderParameterCandidateChips(binding); });
        }

        private void QueueFormCompletions(ActiveVisualForm form)
        {
            if (!host || host.Session == null || form == null) return;
            var caller = host.CreateCaller(); int gen = visualFormGeneration;
            visualCompletionCts ??= new CancellationTokenSource(); var token = visualCompletionCts.Token;
            for (int i = 0; i < form.Fields.Count; i++)
            {
                var f = form.Fields[i]; if (!f.CandidateContainer) continue;
                var sb = new System.Text.StringBuilder(form.Command.Name);
                for (int p = 0; p < f.Index; p++) sb.Append(' ').Append(ConsoleVisualCatalogHelper.FormatArgumentToken(string.IsNullOrWhiteSpace(form.Fields[p].ReadValue()) ? "0" : form.Fields[p].ReadValue()));
                string partial = sb.Append(' ').ToString();
                pendingParamCompletions.Add(new PendingParameterCompletion { Generation = gen, Field = f, Task = host.Session.CompleteAsync(partial, partial.Length, caller, token, limit: 64) });
            }
        }

        private void RenderParameterCandidateChips(ParameterFieldBinding field)
        {
            if (!field.CandidateContainer) return;
            ClearChildren(field.CandidateContainer);
            string filter = (field.CurrentFilter ?? string.Empty).Trim();
            var matched = field.AllCandidates.Where(c => string.IsNullOrEmpty(filter) || ConsoleFuzzyMatcher.ScoreArgument(filter, c.Value, c.Label, c.Description) >= 0).ToList();
            if (matched.Count == 0 && !string.IsNullOrEmpty(filter)) matched.AddRange(field.AllCandidates);
            if (matched.Count == 0) { field.CandidateContainer.gameObject.SetActive(false); RebuildLayoutBottomUp(field.CandidateContainer); return; }

            int total = matched.Count, cap = field.Expanded ? 24 : 3;
            if (matched.Count > cap) matched.RemoveRange(cap, matched.Count - cap);
            bool hasMore = !field.Expanded && total > matched.Count;
            int chipCount = matched.Count + (hasMore ? 1 : 0);
            field.CandidateContainer.gameObject.SetActive(true);
            float maxW = ResolveCandidateRowWidth(field.CandidateContainer);
            float moreW = hasMore ? Mathf.Clamp(EstimateTextPixels("+" + (total - matched.Count), 10) + 16f, 40f, 56f) : 0f;
            string[] chipLabels = ResolveCandidateChipLabels(matched, maxW, moreW, hasMore, out float maxChipPx);
            string cur = (field.ReadValue() ?? string.Empty).Trim();
            BuildChipFlow(field.CandidateContainer, "CandRow", chipCount, maxW, 21f, 5f,
                i => i < matched.Count ? Mathf.Clamp(EstimateTextPixels(chipLabels[i], 10) + 18f, 46f, maxChipPx) : moreW,
                (row, i, w) =>
                {
                    if (i == matched.Count)
                    {
                        var moreBtn = MakeVisualButton(row, "Cand_More", "+" + (total - matched.Count), FlatFormBgColor, MutedColor, 10, () => { field.Expanded = true; RenderParameterCandidateChips(field); });
                        SetLayout(moreBtn, w: w, h: 21f);
                        Hint(moreBtn.gameObject, "展开其余 " + (total - matched.Count) + " 个候选");
                        return;
                    }
                    var item = matched[i]; string val = item.Value; bool sel = string.Equals(cur, val, StringComparison.OrdinalIgnoreCase);
                    var chip = MakeVisualButton(row, "Cand_" + i, chipLabels[i], sel ? ChipActiveBgColor : SurfaceColor, sel ? AccentColor : SecondaryTextColor, 10, () => { field.WriteValue(val); field.CurrentFilter = string.Empty; RenderParameterCandidateChips(field); });
                    SetLayout(chip, w: w, h: 21f);
                    if (!string.IsNullOrEmpty(item.Description)) Hint(chip.gameObject, val + " · " + item.Description);
                    else if (!string.Equals(chipLabels[i], val, StringComparison.Ordinal)) Hint(chip.gameObject, val);
                });
            RebuildLayoutBottomUp(field.CandidateContainer);
        }

        private static string[] ResolveCandidateChipLabels(List<ConsoleCompletionItem> matched, float maxW, float moreW, bool hasMore, out float maxChipPx)
        {
            var rawLabels = new string[matched.Count];
            for (int i = 0; i < matched.Count; i++) rawLabels[i] = string.IsNullOrEmpty(matched[i].Label) ? matched[i].Value : matched[i].Label;
            int commonPrefix = ConsoleVisualCatalogHelper.ComputeCommonPrefixLength(rawLabels);
            int maxChipUnits = hasMore ? 22 : 26;
            var chipLabels = FormatChipLabels(rawLabels, commonPrefix, maxChipUnits);
            maxChipPx = Mathf.Min(210f, maxW);
            if (!hasMore) return chipLabels;
            float naturalSum = 0f;
            for (int i = 0; i < matched.Count; i++) naturalSum += Mathf.Clamp(EstimateTextPixels(chipLabels[i], 10) + 18f, 46f, maxChipPx);
            float avail = maxW - moreW - matched.Count * 5f;
            if (naturalSum <= avail) return chipLabels;
            maxChipPx = Mathf.Clamp(avail / Mathf.Max(1, matched.Count), 78f, 176f);
            int fittedUnits = Mathf.Max(8, Mathf.FloorToInt((maxChipPx - 16f) / 6.0f));
            return fittedUnits < maxChipUnits ? FormatChipLabels(rawLabels, commonPrefix, fittedUnits) : chipLabels;
        }

        private static string[] FormatChipLabels(string[] rawLabels, int commonPrefix, int maxUnits)
        {
            var result = new string[rawLabels.Length];
            for (int i = 0; i < rawLabels.Length; i++) result[i] = ConsoleVisualCatalogHelper.FormatChipLabel(rawLabels[i], commonPrefix, maxUnits);
            return result;
        }

        private float ResolveCandidateRowWidth(RectTransform c)
        {
            float pw = panel ? panel.sizeDelta.x : preferredSize.x;
            float est = viewMode == ConsoleViewMode.Commands
                ? (commandDetailColumn && commandDetailColumn.rect.width > 160f ? commandDetailColumn.rect.width : Mathf.Max(340f, pw - (commandsShowGroups ? 360f : 232f))) - 48f
                : (quickBodyRoot && quickBodyRoot.rect.width > 200f ? quickBodyRoot.rect.width : Mathf.Max(380f, pw - 150f)) - 84f;
            return Mathf.Max(260f, Mathf.Max(c ? c.rect.width : 0f, est));
        }

        private void RebuildLayoutBottomUp(RectTransform leaf)
        {
            Canvas.ForceUpdateCanvases();
            var stop = viewMode == ConsoleViewMode.Commands ? commandDetailContent : quickBodyContent;
            for (var cur = leaf; cur; cur = cur.parent as RectTransform) { LayoutRebuilder.ForceRebuildLayoutImmediate(cur); if (cur == stop) break; }
            if (stop) LayoutRebuilder.ForceRebuildLayoutImmediate(stop);
        }

        private static string[] ReadFormValues(ActiveVisualForm form) => form.Fields.Select(f => f.ReadValue() ?? string.Empty).ToArray();

        // ───────────────────────────── Shared UI Primitives ─────────────────────────────

        private bool ShouldSwallowVisualFieldEvent(Event evt) => evt != null && !IsComposing && (evt.keyCode == KeyCode.Escape || ShouldSwallowToggleEvent(evt.keyCode, evt.character));

        private static void SetLayout(Component c, float w = -1f, float h = -1f, float flexW = 0f, float minW = -1f, float minH = -1f)
        {
            var le = c.gameObject.GetComponent<LayoutElement>() ?? c.gameObject.AddComponent<LayoutElement>();
            if (w >= 0f) le.preferredWidth = w; if (h >= 0f) le.preferredHeight = h;
            if (flexW > 0f) le.flexibleWidth = flexW; if (minW >= 0f) le.minWidth = minW; if (minH >= 0f) le.minHeight = minH;
        }

        private Text AddChrome(Transform parent, string name, string text, int size, Color color, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax, TextAnchor align = TextAnchor.MiddleLeft, bool bold = false)
        {
            var lbl = Chrome(name, parent, text, size); lbl.color = color; lbl.alignment = align;
            if (bold) lbl.fontStyle = FontStyle.Bold;
            Stretch(lbl.rectTransform, min, max, offMin, offMax);
            return lbl;
        }

        private static RectTransform MakeVStack(Transform parent, string name, float spacing, int padH, int padV, Color? bg = null)
        {
            var r = Rect(name, parent); if (bg.HasValue) Surface(r, bg.Value, 6).raycastTarget = false;
            var vl = r.gameObject.AddComponent<VerticalLayoutGroup>(); vl.spacing = spacing; vl.padding = new RectOffset(padH, padH, padV, padV);
            vl.childControlWidth = vl.childControlHeight = vl.childForceExpandWidth = true; vl.childForceExpandHeight = false;
            r.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return r;
        }

        private static RectTransform MakeHRow(Transform parent, string name, float height, float spacing, bool expandWidth = false)
        {
            var r = Rect(name, parent); SetLayout(r, h: height);
            var hl = r.gameObject.AddComponent<HorizontalLayoutGroup>(); hl.spacing = spacing;
            hl.childControlWidth = hl.childControlHeight = hl.childForceExpandHeight = true; hl.childForceExpandWidth = expandWidth;
            return r;
        }

        private static void BuildChipFlow(RectTransform parent, string rowName, int count, float maxW, float rowH, float spacing, Func<int, float> getW, Action<RectTransform, int, float> addChip)
        {
            RectTransform row = null; float used = 0f;
            for (int i = 0; i < count; i++)
            {
                float w = getW(i);
                if (row == null || (used > 0f && used + spacing + w > maxW)) { row = MakeHRow(parent, rowName, rowH, spacing); used = 0f; }
                addChip(row, i, w); used += (used > 0f ? spacing : 0f) + w;
            }
        }

        private RectTransform MakeNavRow(RectTransform parent, string name, bool active, float height, Action onClick, bool hasTick = false)
        {
            var row = Rect(name, parent); SetLayout(row, h: height);
            var btn = row.gameObject.AddComponent<Button>(); btn.targetGraphic = Surface(row, Color.white, 5); btn.navigation = new Navigation { mode = Navigation.Mode.None };
            ApplyFlatButtonTint(btn, active ? ActivePillColor : GhostButtonColor, active ? HoverTintColor : new Color(.20f, .22f, .29f, .40f), PressTintColor);
            btn.onClick.AddListener(() => onClick());
            if (active && hasTick) { var tick = Rect("ActiveBar", row); Stretch(tick, Vector2.zero, new Vector2(0, 1), new Vector2(0, 7), new Vector2(2, -7)); var img = tick.gameObject.AddComponent<Image>(); img.color = AccentColor; img.raycastTarget = false; }
            return row;
        }

        private static void AddHorizontalHairline(RectTransform parent, string name, Color color) { var l = Rect(name, parent); SetLayout(l, h: 1f); var img = l.gameObject.AddComponent<Image>(); img.color = color; img.raycastTarget = false; }
        private static RectTransform AddVerticalHairline(RectTransform parent, string name, float x, float topOffset) { var l = Rect(name, parent); Stretch(l, Vector2.zero, new Vector2(0, 1), new Vector2(x, 0), new Vector2(x + 1f, topOffset)); var img = l.gameObject.AddComponent<Image>(); img.color = DividerColor; img.raycastTarget = false; return l; }

        private ScrollRect MakeScroll(Transform parent, string name, Vector2 min, Vector2 max, float spacing, int padH, int padV, out RectTransform content)
        {
            var root = Rect(name, parent); Stretch(root, Vector2.zero, Vector2.one, min, max);
            var sr = root.gameObject.AddComponent<ScrollRect>(); sr.horizontal = false; sr.vertical = true; sr.movementType = ScrollRect.MovementType.Clamped; sr.scrollSensitivity = 30f;
            var vp = Rect("Viewport", root); Stretch(vp, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-6, 0));
            vp.gameObject.AddComponent<Image>().color = GhostButtonColor; vp.gameObject.AddComponent<RectMask2D>();
            content = MakeVStack(vp, "Content", spacing, padH, padV);
            content.anchorMin = new Vector2(0, 1); content.anchorMax = Vector2.one; content.pivot = new Vector2(.5f, 1); content.offsetMin = content.offsetMax = Vector2.zero;

            var track = Rect("Scrollbar", root); Stretch(track, new Vector2(1, 0), Vector2.one, new Vector2(-4, 4), new Vector2(-1, -4));
            track.gameObject.AddComponent<Image>().color = new Color(.68f, .73f, .84f, .06f);
            var handle = Rect("Handle", track); Stretch(handle, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var hImg = handle.gameObject.AddComponent<Image>(); hImg.color = new Color(.68f, .73f, .84f, .28f);
            var sb = track.gameObject.AddComponent<Scrollbar>(); sb.handleRect = handle; sb.targetGraphic = hImg; sb.direction = Scrollbar.Direction.BottomToTop; sb.navigation = new Navigation { mode = Navigation.Mode.None };
            sr.viewport = vp; sr.content = content; sr.verticalScrollbar = sb; sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return sr;
        }

        private Button CreateVisualButtonBase(Transform parent, string name, Color bgColor, Color hoverColor, Action action, out RectTransform rect)
        {
            rect = Rect(name, parent);
            var btn = rect.gameObject.AddComponent<Button>();
            btn.targetGraphic = Surface(rect, Color.white, 5);
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            ApplyFlatButtonTint(btn, bgColor, hoverColor, PressTintColor);
            btn.onClick.AddListener(() => action());
            return btn;
        }

        private Button MakeFlatIconTextButton(Transform parent, string name, ConsoleGlyph glyph, string label, Color textColor, int size, Action action)
        {
            var btn = CreateVisualButtonBase(parent, name, GhostButtonColor, new Color(.22f, .24f, .32f, .46f), action, out var rect);
            float labelW = Mathf.Max(28f, EstimateTextPixels(label, size) + 4f);
            float halfW = (14f + 5f + labelW) * 0.5f;
            var icon = Icon("Icon", rect, glyph); icon.color = textColor;
            Stretch(icon.rectTransform, new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(-halfW, -7), new Vector2(-halfW + 14f, 7));
            AddChrome(rect, "Label", label, size, textColor, new Vector2(.5f, 0), new Vector2(.5f, 1), new Vector2(-halfW + 19f, 0), new Vector2(halfW, 0), TextAnchor.MiddleLeft);
            return btn;
        }

        private Button MakeVisualIconButton(Transform parent, string name, ConsoleGlyph glyph, Color bgColor, Color iconColor, string hint, Action action)
        {
            Color hover = bgColor.a < .05f ? new Color(.20f, .22f, .29f, .44f) : new Color(Mathf.Min(1f, bgColor.r + .09f), Mathf.Min(1f, bgColor.g + .10f), Mathf.Min(1f, bgColor.b + .12f), Mathf.Min(1f, bgColor.a + .18f));
            var btn = CreateVisualButtonBase(parent, name, bgColor, hover, action, out var rect);
            var icon = Icon("Icon", rect, glyph); icon.color = iconColor;
            Stretch(icon.rectTransform, new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(-7, -7), new Vector2(7, 7));
            if (!string.IsNullOrEmpty(hint)) Hint(rect.gameObject, hint);
            return btn;
        }

        private Button MakeVisualButton(Transform parent, string name, string label, Color bgColor, Color textColor, int size, Action action)
        {
            Color hover = bgColor.a < .05f ? new Color(.20f, .22f, .29f, .44f) : new Color(Mathf.Min(1f, bgColor.r + .09f), Mathf.Min(1f, bgColor.g + .10f), Mathf.Min(1f, bgColor.b + .12f), Mathf.Min(1f, bgColor.a + .18f));
            var btn = CreateVisualButtonBase(parent, name, bgColor, hover, action, out var rect);
            AddChrome(rect, "Label", label, size, textColor, Vector2.zero, Vector2.one, new Vector2(6, 0), new Vector2(-6, 0), TextAnchor.MiddleCenter);
            return btn;
        }

        private static Color SemanticColor(ConsoleQuickItemAccent a, bool dot) =>
            a == ConsoleQuickItemAccent.Primary ? (dot ? new Color(.56f, .61f, .99f) : new Color(.68f, .73f, 1f))
            : a == ConsoleQuickItemAccent.Success ? (dot ? new Color(.32f, .90f, .54f) : new Color(.52f, .92f, .68f))
            : a == ConsoleQuickItemAccent.Warning ? (dot ? new Color(.99f, .78f, .22f) : new Color(.98f, .82f, .46f))
            : a == ConsoleQuickItemAccent.Danger ? (dot ? new Color(.98f, .46f, .46f) : new Color(.98f, .58f, .60f))
            : (dot ? new Color(.52f, .55f, .62f) : TextColor);

        private static void ClearChildren(RectTransform parent)
        {
            if (!parent) return;
            for (int i = parent.childCount - 1; i >= 0; i--) { var c = parent.GetChild(i); c.gameObject.SetActive(false); c.SetParent(null, false); Destroy(c.gameObject); }
        }
    }
}
