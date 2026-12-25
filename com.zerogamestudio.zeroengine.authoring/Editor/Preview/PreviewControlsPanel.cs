using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Preview.Editor
{
    /// <summary>
    /// Master-detail UI for declarative feature gates and legacy development previews.
    /// Merely opening or filtering it is strictly read-only.
    /// </summary>
    public sealed class PreviewControlsPanel : IEditorWorkspacePanel, IEditorWorkspaceFullWidthPanel
    {
        private const float SplitThresholdWidth = 680f;

        private readonly PreviewController controller;
        private FeatureGateFilterMode filterMode;
        private string selectedGroupName;
        private string selectedEntryId;
        private string searchQuery = string.Empty;
        private int choice;
        private string selectionId, message, plan;
        private Vector2 listScroll, detailScroll;

        private GUIStyle rowTitleStyle;
        private GUIStyle rowMetaStyle;
        private GUIStyle badgeStyle;
        private GUIStyle detailTitleStyle;
        private GUIStyle detailMetaStyle;
        private GUIStyle monoWrapStyle;

        public PreviewControlsPanel(PreviewController controller) : this(controller, null) { }

        public PreviewControlsPanel(PreviewController controller, string initialGroup)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            selectedGroupName = initialGroup;
        }

        public float RefreshInterval => .5f;
        public void Activate(EditorWorkspacePanelContext context) { }
        public void Deactivate() { }
        public void Dispose() { }
        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            if (controller.Entries.Count == 0)
            {
                EditorGUILayout.HelpBox("没有登记的预览。", MessageType.Info);
                return;
            }

            EnsureStyles();
            var all = controller.Entries;
            var summary = controller.SummarizeFeatureGates();
            float availableWidth = context != null && context.AvailableWidth > 0f
                ? context.AvailableWidth
                : EditorGUIUtility.currentViewWidth;

            DrawSummaryAndFilterBar(all, summary, availableWidth);

            var filteredByModeAndSearch = FeatureGateInventory.Filter(all, filterMode, searchQuery);
            var groups = filteredByModeAndSearch
                .Select(e => e.Definition.Group ?? string.Empty)
                .Distinct()
                .ToArray();

            if (selectedGroupName != null && Array.IndexOf(groups, selectedGroupName) < 0)
                selectedGroupName = null;

            DrawGroupAndSearchBar(groups, availableWidth);

            var entries = filteredByModeAndSearch
                .Where(e => selectedGroupName == null || e.Definition.Group == selectedGroupName)
                .ToArray();

            if (entries.Length == 0)
            {
                EditorGUILayout.HelpBox("当前筛选或搜索条件下没有匹配的功能。", MessageType.Info);
                if (!string.IsNullOrEmpty(message))
                    EditorGUILayout.HelpBox(message, MessageType.Info);
                return;
            }

            PreviewRegistration active = ResolveSelectedEntry(entries);
            bool split = availableWidth >= SplitThresholdWidth;

            if (split)
            {
                float listWidth = Mathf.Clamp(availableWidth * 0.38f, 270f, 380f);
                using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(listWidth), GUILayout.ExpandHeight(true)))
                        DrawEntryList(entries, all.Count, active, boundedHeight: false);

                    GUILayout.Space(8f);

                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true)))
                    using (var sv = new EditorGUILayout.ScrollViewScope(detailScroll))
                    {
                        detailScroll = sv.scrollPosition;
                        DrawDetailPane(active, entries, context);
                    }
                }
            }
            else
            {
                DrawEntryList(entries, all.Count, active, boundedHeight: true);
                GUILayout.Space(6f);
                DrawDetailPane(active, entries, context);
            }
        }

        private void DrawSummaryAndFilterBar(
            IReadOnlyList<PreviewRegistration> all,
            FeatureGateInventorySnapshot summary, float width)
        {
            using (EditorUiGUILayout.Section("功能门控总览"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(summary.FormatHeadline(), EditorStyles.wordWrappedLabel);
                    if (GUILayout.Button("复制未开放清单", GUILayout.Width(116f), GUILayout.Height(20f)))
                    {
                        EditorGUIUtility.systemCopyBuffer = summary.FormatClosedList();
                        message = "已复制默认关闭的新功能清单。";
                    }
                }

                GUILayout.Space(4f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    var labels = new[] { $"全部 {all.Count}", $"默认关闭 {summary.ClosedInProductionCount}",
                        $"开发中 {summary.InDevelopmentCount}", $"待发布 {summary.DisabledByDefaultCount}",
                        $"已发布 {summary.ReleasedCount}", $"本次已开 {summary.SessionEnabledGateCount}" };
                    int next = (int)filterMode;
                    if (width < SplitThresholdWidth)
                    {
                        next = EditorGUILayout.Popup((int)filterMode, labels);
                    }
                    else
                    {
                        for (int i = 0; i < labels.Length; i++)
                        {
                            if (EditorUiGUILayout.SelectionButton(labels[i], i == (int)filterMode, GUILayout.Height(21f)))
                                next = i;
                        }
                        GUILayout.FlexibleSpace();
                    }
                    if (next != (int)filterMode)
                    {
                        filterMode = (FeatureGateFilterMode)next;
                        selectedGroupName = null;
                        listScroll = Vector2.zero;
                        ClearTransientFeedback();
                    }
                }
            }
        }

        private void DrawGroupAndSearchBar(string[] groups, float width)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var labels = new string[groups.Length + 1];
                labels[0] = "全部分组";
                for (int i = 0; i < groups.Length; i++)
                    labels[i + 1] = string.IsNullOrEmpty(groups[i]) ? "未分组" : groups[i];
                int current = selectedGroupName == null ? 0 : Array.IndexOf(groups, selectedGroupName) + 1;
                int next = EditorGUILayout.Popup(current, labels, GUILayout.Width(Mathf.Clamp(width * .36f, 80f, 210f)));
                if (next != current)
                {
                    selectedGroupName = next == 0 ? null : groups[next - 1];
                    listScroll = Vector2.zero;
                    ClearTransientFeedback();
                }

                GUILayout.FlexibleSpace();
                GUILayout.Label("搜索", EditorStyles.miniLabel, GUILayout.Width(28f));
                string nextSearch = EditorGUILayout.TextField(searchQuery, EditorStyles.toolbarSearchField, GUILayout.MinWidth(52f), GUILayout.ExpandWidth(true));
                if (!string.Equals(nextSearch, searchQuery, StringComparison.Ordinal))
                {
                    searchQuery = nextSearch;
                    listScroll = Vector2.zero;
                    ClearTransientFeedback();
                }

                if (!string.IsNullOrEmpty(searchQuery) && GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20f)))
                {
                    searchQuery = string.Empty;
                    listScroll = Vector2.zero;
                    GUI.FocusControl(null);
                    ClearTransientFeedback();
                }
            }
            GUILayout.Space(4f);
        }

        private PreviewRegistration ResolveSelectedEntry(PreviewRegistration[] entries)
        {
            if (!string.IsNullOrEmpty(selectedEntryId))
            {
                var found = entries.FirstOrDefault(e =>
                    string.Equals(e.Definition.Id, selectedEntryId, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found;
            }

            selectedEntryId = entries[0].Definition.Id;
            choice = 0;
            selectionId = null;
            plan = null;
            return entries[0];
        }

        private void DrawEntryList(
            PreviewRegistration[] entries,
            int totalCount,
            PreviewRegistration active,
            bool boundedHeight)
        {
            var palette = EditorUiPalette.Current;
            using (EditorUiGUILayout.Section($"功能列表（{entries.Length} / {totalCount}）"))
            {
                GUILayoutOption[] scrollOptions = boundedHeight
                    ? new[] { GUILayout.Height(Mathf.Min(210f, entries.Length * 46f + 8f)) }
                    : new[] { GUILayout.MinHeight(420f), GUILayout.ExpandHeight(true) };

                using (var sv = new EditorGUILayout.ScrollViewScope(listScroll, scrollOptions))
                {
                    listScroll = sv.scrollPosition;
                    for (int i = 0; i < entries.Length; i++)
                    {
                        var entry = entries[i];
                        bool isSelected = ReferenceEquals(entry, active);
                        DrawEntryRow(entry, isSelected, i % 2 == 1, palette);
                    }
                }
            }
        }

        private void DrawEntryRow(PreviewRegistration entry, bool isSelected, bool altRow, EditorUiPalette palette)
        {
            var def = entry.Definition;
            bool hasGate = FeatureGateRuntime.TryGet(def.Id, out var gate);
            bool gateEnabled = hasGate && FeatureGateRuntime.IsEnabled(gate.Id);

            string badgeText;
            Color badgeColor;
            if (hasGate)
            {
                string state = gateEnabled ? "开" : "关";
                badgeText = $"{state} · {FeatureGateInventory.ShortStageLabel(gate.Stage)}";
                badgeColor = gateEnabled
                    ? palette.Success
                    : (gate.Stage == FeatureReleaseStage.InDevelopment ? palette.Warning : palette.MutedText);
            }
            else
            {
                badgeText = FeatureGateInventory.ShortModeLabel(def.Mode);
                badgeColor = palette.MutedText;
            }

            Rect rowRect = GUILayoutUtility.GetRect(0f, 44f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                if (isSelected)
                {
                    Color fill = palette.Selection;
                    fill.a = 0.42f;
                    EditorGUI.DrawRect(rowRect, fill);
                    EditorGUI.DrawRect(new Rect(rowRect.x, rowRect.y, 3f, rowRect.height), palette.Accent);
                }
                else if (altRow)
                {
                    Color fill = palette.RaisedSurface;
                    fill.a = 0.45f;
                    EditorGUI.DrawRect(rowRect, fill);
                }

                Color sep = palette.Border;
                sep.a = 0.16f;
                EditorGUI.DrawRect(new Rect(rowRect.x, rowRect.yMax - 1f, rowRect.width, 1f), sep);
            }

            if (Event.current.type == EventType.MouseDown && rowRect.Contains(Event.current.mousePosition))
            {
                if (!isSelected)
                {
                    selectedEntryId = def.Id;
                    choice = 0;
                    selectionId = null;
                    message = null;
                    plan = null;
                    GUI.FocusControl(null);
                }
                Event.current.Use();
            }

            const float padX = 8f;
            float badgeWidth = Mathf.Max(68f, badgeStyle.CalcSize(new GUIContent(badgeText)).x + 12f);
            Rect titleRect = new Rect(rowRect.x + padX, rowRect.y + 4f, Mathf.Max(40f, rowRect.width - badgeWidth - padX * 2f - 4f), 18f);
            Rect badgeRect = new Rect(rowRect.xMax - badgeWidth - padX + 2f, rowRect.y + 5f, badgeWidth, 16f);
            Rect metaRect = new Rect(rowRect.x + padX, rowRect.y + 23f, Mathf.Max(40f, rowRect.width - padX * 2f), 16f);

            GUI.Label(titleRect, def.Title, rowTitleStyle);

            if (Event.current.type == EventType.Repaint)
            {
                Color pillBg = badgeColor;
                pillBg.a = 0.18f;
                EditorGUI.DrawRect(badgeRect, pillBg);
            }
            Color prevContent = GUI.contentColor;
            GUI.contentColor = badgeColor;
            GUI.Label(badgeRect, badgeText, badgeStyle);
            GUI.contentColor = prevContent;

            string groupLabel = string.IsNullOrEmpty(def.Group) ? "未分组" : def.Group;
            string rootSuffix = hasGate && gate.DevelopmentAssetRoots.Count > 0
                ? $" · 隔离目录 {gate.DevelopmentAssetRoots.Count} 个"
                : string.Empty;
            GUI.Label(metaRect, $"{def.Id} · {groupLabel}{rootSuffix}", rowMetaStyle);
        }

        private void DrawDetailPane(
            PreviewRegistration entry,
            PreviewRegistration[] visibleEntries,
            EditorWorkspacePanelContext context)
        {
            var definition = entry.Definition;
            bool hasGate = FeatureGateRuntime.TryGet(definition.Id, out var gate);

            using (EditorUiGUILayout.Section("功能详情"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(definition.Title, detailTitleStyle);
                    GUILayout.FlexibleSpace();
                    if (hasGate)
                    {
                        bool enabled = FeatureGateRuntime.IsEnabled(gate.Id);
                        EditorUiGUILayout.StatusLabel(
                            gate.StageLabel,
                            enabled ? EditorUiStatus.Success : EditorUiStatus.Warning);
                    }
                    else
                    {
                        EditorUiGUILayout.StatusLabel(
                            FeatureGateInventory.ShortModeLabel(definition.Mode),
                            EditorUiStatus.Neutral);
                    }
                }

                string groupLabel = string.IsNullOrEmpty(definition.Group) ? "未分组" : definition.Group;
                EditorGUILayout.LabelField($"ID：{definition.Id}  ｜  分组：{groupLabel}", detailMetaStyle);
                GUILayout.Space(4f);
                EditorGUILayout.LabelField(definition.Rule, EditorStyles.wordWrappedLabel);

                if (hasGate && gate.DevelopmentAssetRoots.Count > 0)
                {
                    GUILayout.Space(6f);
                    EditorGUILayout.LabelField("开发隔离目录（构建前自动审计防泄漏）：", EditorStyles.miniBoldLabel);
                    foreach (string root in gate.DevelopmentAssetRoots)
                        EditorGUILayout.LabelField("• " + root, monoWrapStyle);
                }
            }

            using (EditorUiGUILayout.Section("当前状态与控制"))
            {
                EditorGUILayout.LabelField(entry.Adapter.ReadStatus(), EditorStyles.wordWrappedLabel);
                if (definition.Mode == PreviewMode.Selection)
                {
                    var choices = entry.Adapter.Choices ?? Array.Empty<PreviewChoice>();
                    if (choices.Count > 0)
                    {
                        int found = Enumerable.Range(0, choices.Count).FirstOrDefault(i => choices[i].Id == selectionId);
                        choice = EditorGUILayout.Popup("候选配置", Mathf.Clamp(found, 0, choices.Count - 1), choices.Select(c => c.Title).ToArray());
                        selectionId = choices[choice].Id;
                    }
                    else
                    {
                        selectionId = "";
                        EditorGUILayout.HelpBox("没有可用候选；不会自动生成或修改正式配置。", MessageType.Info);
                    }
                }

                string start = definition.Mode == PreviewMode.Selection ? "start" : "on";
                string stop = definition.Mode == PreviewMode.Selection ? "stop" : "off";
                if (definition.Mode != PreviewMode.Information)
                {
                    GUILayout.Space(4f);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        DrawAction(start, definition.Mode == PreviewMode.Selection ? "试用选中候选" : "开启", entry, context, primary: true);
                        DrawAction(stop, "关闭并恢复", entry, context, primary: false);
                    }
                    string reason = controller.CanExecute(definition.Id, new PreviewRequest(start, selectionId, PreviewOrigin.Dashboard));
                    if (reason != null)
                        EditorGUILayout.LabelField(reason, EditorStyles.wordWrappedMiniLabel);
                }

                if (!string.IsNullOrWhiteSpace(definition.Entrance))
                {
                    GUILayout.Space(4f);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField("入口：" + definition.Entrance, monoWrapStyle);
                        if (GUILayout.Button("复制入口", EditorStyles.miniButton, GUILayout.Width(64f)))
                        {
                            EditorGUIUtility.systemCopyBuffer = definition.Entrance;
                            message = "已复制入口命令。";
                        }
                    }
                }
            }

            using (EditorUiGUILayout.Section("正式采用与清理"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("查看本项采用清单"))
                        plan = PreviewAdoptionPlan.Describe(new[] { entry });
                    if (GUILayout.Button("复制当前列表采用清单"))
                    {
                        EditorGUIUtility.systemCopyBuffer = PreviewAdoptionPlan.Describe(visibleEntries);
                        message = $"已复制当前列表 {visibleEntries.Length} 项的采用清单。";
                    }
                }
                if (!string.IsNullOrEmpty(plan))
                {
                    GUILayout.Space(4f);
                    EditorGUILayout.LabelField(plan, EditorStyles.wordWrappedMiniLabel);
                }
                EditorGUILayout.LabelField("这里只检查和展示接入边界；不修改正式引用、源码或版本计划。", EditorStyles.wordWrappedMiniLabel);
            }

            if (!string.IsNullOrEmpty(message))
                EditorGUILayout.HelpBox(message, MessageType.Info);
        }

        private void ClearTransientFeedback()
        {
            choice = 0;
            selectionId = null;
            message = null;
            plan = null;
        }

        private void EnsureStyles()
        {
            var palette = EditorUiPalette.Current;
            if (rowTitleStyle == null)
            {
                rowTitleStyle = new GUIStyle(EditorStyles.boldLabel)
                {
                    clipping = TextClipping.Clip,
                    alignment = TextAnchor.MiddleLeft
                };
            }
            if (rowMetaStyle == null)
            {
                rowMetaStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    clipping = TextClipping.Clip,
                    alignment = TextAnchor.MiddleLeft
                };
            }
            rowMetaStyle.normal.textColor = palette.MutedText;

            if (badgeStyle == null)
            {
                badgeStyle = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip
                };
            }

            if (detailTitleStyle == null)
            {
                detailTitleStyle = new GUIStyle(EditorStyles.boldLabel)
                {
                    fontSize = 14,
                    wordWrap = true
                };
            }

            if (detailMetaStyle == null)
            {
                detailMetaStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    wordWrap = true
                };
            }
            detailMetaStyle.normal.textColor = palette.MutedText;

            if (monoWrapStyle == null)
            {
                monoWrapStyle = new GUIStyle(EditorStyles.wordWrappedMiniLabel);
            }
            monoWrapStyle.normal.textColor = palette.MutedText;
        }

        private void DrawAction(string action, string label, PreviewRegistration entry, EditorWorkspacePanelContext context, bool primary)
        {
            using (new EditorGUI.DisabledScope(controller.CanExecute(entry.Definition.Id, new PreviewRequest(action, selectionId, PreviewOrigin.Dashboard)) != null))
            {
                bool clicked = primary
                    ? EditorUiGUILayout.PrimaryButton(label, GUILayout.Height(24f))
                    : GUILayout.Button(label, GUILayout.Height(24f));
                if (clicked)
                    Apply(action, entry.Definition.Id, selectionId, context);
            }
        }

        private async void Apply(string action, string id, string candidate, EditorWorkspacePanelContext context)
        {
            try { message = await controller.ExecuteAsync(action, id, candidate, PreviewOrigin.Dashboard); }
            catch (Exception error) { message = "操作未成功，已请求清理：" + error.Message; }
            finally { if (context?.Owner) context.RequestRepaint(); }
        }
    }
}
