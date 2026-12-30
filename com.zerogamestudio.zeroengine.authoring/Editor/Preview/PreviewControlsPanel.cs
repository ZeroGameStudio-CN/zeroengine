using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Preview.Editor
{
    /// <summary>
    /// Native Morandi UI Toolkit Master-Detail UI for declarative feature gates and legacy previews.
    /// Merely opening or filtering it is strictly read-only.
    /// </summary>
    public sealed class PreviewControlsPanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceFullWidthPanel
    {
        private readonly PreviewController controller;
        private FeatureGateFilterMode filterMode;
        private string selectedGroupName, selectedEntryId, searchQuery = string.Empty;
        private string selectionId, message, plan;
        private EditorWorkspacePanelContext _ctx;
        private VisualElement _root, _listHost, _detailHost;
        private Label _headlineLabel;
        private ZeSegmentedControl _filterSeg;
        private DropdownField _groupDropdown;
        private ZeSearchBar _searchBar;
        private string[] _currentGroups = Array.Empty<string>();

        public PreviewControlsPanel(PreviewController controller) : this(controller, null) { }

        public PreviewControlsPanel(PreviewController controller, string initialGroup)
        {
            this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
            selectedGroupName = initialGroup;
        }

        public float RefreshInterval => 0f;
        public void Activate(EditorWorkspacePanelContext context) => _ctx = context;
        public void Deactivate() => _root = null;
        public void Dispose() => _root = null;
        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }
        public void OnGUI(EditorWorkspacePanelContext context) { }

        public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
        {
            _ctx = context;
            _root = new VisualElement { style = { flexGrow = 1, flexDirection = FlexDirection.Column, minHeight = 0, minWidth = 0 } };
            ZeTheme.Attach(_root);

            if (controller.Entries.Count == 0)
            {
                _root.Add(new ZeEmptyState("没有登记的预览", "声明 PreviewRegistration 或 FeatureGate 后会自动显示在这里。", ZeIconType.Sliders));
                return _root;
            }

            var top = new VisualElement { style = { paddingLeft = 10, paddingRight = 10, paddingTop = 8, paddingBottom = 6, flexShrink = 0 } };
            var headRow = new VisualElement { style = { marginBottom = 6 } }; headRow.AddToClassList("ze-row");
            _headlineLabel = new Label { enableRichText = false, style = { flexGrow = 1, whiteSpace = WhiteSpace.Normal, fontSize = 11, opacity = 0.85f } };
            headRow.Add(_headlineLabel);
            headRow.Add(ZeTheme.CreateButton("复制未开放清单", () =>
            {
                EditorGUIUtility.systemCopyBuffer = controller.SummarizeFeatureGates().FormatClosedList();
                message = "已复制默认关闭的新功能清单。";
                RenderAll();
            }, ZeButtonVariant.Secondary, true));
            top.Add(headRow);

            _filterSeg = new ZeSegmentedControl(BuildFilterLabels(controller.Entries, controller.SummarizeFeatureGates()), (int)filterMode, minWidthPerOption: 76f);
            _filterSeg.style.marginBottom = 6;
            _filterSeg.SelectionChanged += next => { filterMode = (FeatureGateFilterMode)next; selectedGroupName = null; ClearTransient(); RenderAll(); };
            top.Add(_filterSeg);

            var queryRow = new VisualElement(); queryRow.AddToClassList("ze-row");
            _groupDropdown = new DropdownField { style = { width = 170, marginRight = 8 } };
            _groupDropdown.RegisterValueChangedCallback(e =>
            {
                int i = _groupDropdown.choices.IndexOf(e.newValue);
                selectedGroupName = i <= 0 || i - 1 >= _currentGroups.Length ? null : _currentGroups[i - 1];
                ClearTransient(); RenderAll();
            });
            _searchBar = new ZeSearchBar("搜索功能名称、ID 或分组…") { style = { flexGrow = 1 } };
            _searchBar.SetValueWithoutNotify(searchQuery);
            _searchBar.QueryChanged += q => { searchQuery = q; ClearTransient(); RenderAll(); };
            _searchBar.BindShortcut(_root);
            queryRow.Add(_groupDropdown); queryRow.Add(_searchBar);
            top.Add(queryRow);
            _root.Add(top);

            var split = new VisualElement();
            split.AddToClassList("ze-shell__split");
            ZeTheme.AttachContainerScope(split, 680f, "ze-split--stacked");

            var left = new VisualElement(); left.AddToClassList("ze-shell__sidebar"); left.style.width = 290;
            var leftScroll = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
            _listHost = leftScroll.contentContainer; _listHost.style.paddingTop = 4; _listHost.style.paddingBottom = 4;
            left.Add(leftScroll);

            var right = new VisualElement(); right.AddToClassList("ze-shell__main");
            var rightScroll = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
            _detailHost = rightScroll.contentContainer; _detailHost.AddToClassList("ze-shell__content");
            right.Add(rightScroll);

            split.Add(left); split.Add(right);
            _root.Add(split);
            RenderAll();
            return _root;
        }

        private void RenderAll()
        {
            if (_root == null || _listHost == null) return;
            var all = controller.Entries;
            var summary = controller.SummarizeFeatureGates();
            _headlineLabel.text = summary.FormatHeadline();
            _filterSeg.SetOptions(BuildFilterLabels(all, summary), (int)filterMode);

            var filtered = FeatureGateInventory.Filter(all, filterMode, searchQuery);
            _currentGroups = filtered.Select(e => e.Definition.Group ?? string.Empty).Distinct().ToArray();
            if (selectedGroupName != null && Array.IndexOf(_currentGroups, selectedGroupName) < 0) selectedGroupName = null;

            var groupLabels = new List<string>(_currentGroups.Length + 1) { "全部分组" };
            foreach (string g in _currentGroups) groupLabels.Add(string.IsNullOrEmpty(g) ? "未分组" : g);
            _groupDropdown.choices = groupLabels;
            int gIdx = selectedGroupName == null ? 0 : Array.IndexOf(_currentGroups, selectedGroupName) + 1;
            _groupDropdown.SetValueWithoutNotify(groupLabels[Mathf.Clamp(gIdx, 0, groupLabels.Count - 1)]);

            var entries = filtered.Where(e => selectedGroupName == null || e.Definition.Group == selectedGroupName).ToArray();
            _searchBar.SetMatchCount(entries.Length, all.Count);
            _listHost.Clear(); _detailHost.Clear();

            if (entries.Length == 0)
            {
                _listHost.Add(new ZeEmptyState("无匹配功能", "请调整筛选或搜索词。", ZeIconType.Search));
                if (!string.IsNullOrEmpty(message)) _detailHost.Add(new ZeNoticeBanner(message, null, ZeTone.Info));
                return;
            }

            var active = entries.FirstOrDefault(e => string.Equals(e.Definition.Id, selectedEntryId, StringComparison.OrdinalIgnoreCase)) ?? entries[0];
            if (!string.Equals(selectedEntryId, active.Definition.Id, StringComparison.OrdinalIgnoreCase))
            {
                selectedEntryId = active.Definition.Id; selectionId = null; plan = null;
            }

            foreach (var entry in entries) _listHost.Add(BuildListRow(entry, ReferenceEquals(entry, active)));
            BuildDetailPane(active, entries);
        }

        private VisualElement BuildListRow(PreviewRegistration entry, bool selected)
        {
            var def = entry.Definition;
            bool hasGate = FeatureGateRuntime.TryGet(def.Id, out var gate);
            bool on = hasGate && FeatureGateRuntime.IsEnabled(gate.Id);
            string badge = hasGate ? $"{(on ? "开" : "关")} · {FeatureGateInventory.ShortStageLabel(gate.Stage)}" : FeatureGateInventory.ShortModeLabel(def.Mode);
            ZeTone tone = hasGate ? (on ? ZeTone.Success : gate.Stage == FeatureReleaseStage.InDevelopment ? ZeTone.Warning : ZeTone.Neutral) : ZeTone.Neutral;

            var row = new VisualElement { style = { paddingLeft = 10, paddingRight = 8, paddingTop = 6, paddingBottom = 6, borderBottomWidth = 1, borderBottomColor = new Color(0.5f, 0.5f, 0.5f, 0.14f) } };
            if (selected) { row.style.borderLeftWidth = 3; row.style.borderLeftColor = ZeTheme.ResolveAccentColor(_root); row.style.backgroundColor = new Color(0.35f, 0.45f, 0.55f, 0.18f); }
            var top = new VisualElement(); top.AddToClassList("ze-row");
            top.Add(new Label(def.Title) { enableRichText = false, style = { flexGrow = 1, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis } });
            top.Add(ZeTheme.CreateBadge(badge, tone));
            row.Add(top);

            string grp = string.IsNullOrEmpty(def.Group) ? "未分组" : def.Group;
            string iso = hasGate && gate.DevelopmentAssetRoots.Count > 0 ? $" · 隔离 {gate.DevelopmentAssetRoots.Count}" : string.Empty;
            row.Add(new Label($"{def.Id} · {grp}{iso}") { enableRichText = false, style = { fontSize = 10, opacity = 0.65f, marginTop = 2 } });
            row.RegisterCallback<ClickEvent>(_ => { if (selected) return; selectedEntryId = def.Id; ClearTransient(); RenderAll(); });
            return row;
        }

        private void BuildDetailPane(PreviewRegistration entry, PreviewRegistration[] visible)
        {
            var def = entry.Definition;
            bool hasGate = FeatureGateRuntime.TryGet(def.Id, out var gate);
            var info = new ZeSectionCard(def.Title, ZeCategory.General, ZeIconType.Sliders, true, false);
            info.SetBadgeText(hasGate ? gate.StageLabel : FeatureGateInventory.ShortModeLabel(def.Mode),
                hasGate ? (FeatureGateRuntime.IsEnabled(gate.Id) ? ZeTone.Success : ZeTone.Warning) : ZeTone.Neutral);
            info.Add(new Label($"ID：{def.Id}  ｜  分组：{(string.IsNullOrEmpty(def.Group) ? "未分组" : def.Group)}") { enableRichText = false, style = { fontSize = 11, opacity = 0.72f, marginBottom = 4 } });
            info.Add(new Label(def.Rule) { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal } });
            if (hasGate && gate.DevelopmentAssetRoots.Count > 0)
            {
                info.Add(new Label("开发隔离目录（构建前自动审计防泄漏）：") { style = { fontSize = 11, marginTop = 6, opacity = 0.85f } });
                foreach (string r in gate.DevelopmentAssetRoots) info.Add(new Label("• " + r) { enableRichText = false, style = { fontSize = 11, opacity = 0.7f, whiteSpace = WhiteSpace.Normal } });
            }
            _detailHost.Add(info);

            var ctrl = new ZeSectionCard("当前状态与控制", ZeCategory.Timing, ZeIconType.Activity, true, false);
            ctrl.Add(new Label(entry.Adapter.ReadStatus()) { enableRichText = false, style = { whiteSpace = WhiteSpace.Normal, marginBottom = 6 } });
            if (def.Mode == PreviewMode.Selection)
            {
                var choices = entry.Adapter.Choices ?? Array.Empty<PreviewChoice>();
                if (choices.Count > 0)
                {
                    int idx = Math.Max(0, Enumerable.Range(0, choices.Count).FirstOrDefault(i => choices[i].Id == selectionId));
                    selectionId = choices[idx].Id;
                    var titles = choices.Select(c => c.Title).ToList();
                    var dd = new DropdownField("候选配置", titles, idx);
                    dd.RegisterValueChangedCallback(e => { int n = titles.IndexOf(e.newValue); if (n >= 0) { selectionId = choices[n].Id; RenderAll(); } });
                    ctrl.Add(dd);
                }
                else { selectionId = string.Empty; ctrl.Add(new ZeNoticeBanner("没有可用候选", "不会自动生成或修改正式配置。", ZeTone.Info)); }
            }

            if (def.Mode != PreviewMode.Information)
            {
                string start = def.Mode == PreviewMode.Selection ? "start" : "on", stop = def.Mode == PreviewMode.Selection ? "stop" : "off";
                var row = new VisualElement { style = { marginTop = 6 } }; row.AddToClassList("ze-row"); row.AddToClassList("ze-row--wrap");
                var b1 = ZeTheme.CreateButton(def.Mode == PreviewMode.Selection ? "试用选中候选" : "开启", () => Apply(start, def.Id, selectionId), ZeButtonVariant.Primary);
                var b2 = ZeTheme.CreateButton("关闭并恢复", () => Apply(stop, def.Id, selectionId), ZeButtonVariant.Secondary);
                string startReason = controller.CanExecute(def.Id, new PreviewRequest(start, selectionId, PreviewOrigin.Dashboard));
                b1.SetEnabled(startReason == null); b1.style.marginRight = 6;
                b2.SetEnabled(controller.CanExecute(def.Id, new PreviewRequest(stop, selectionId, PreviewOrigin.Dashboard)) == null);
                row.Add(b1); row.Add(b2); ctrl.Add(row);
                if (startReason != null) ctrl.Add(new Label(startReason) { enableRichText = false, style = { fontSize = 11, opacity = 0.72f, marginTop = 4, whiteSpace = WhiteSpace.Normal } });
            }

            if (!string.IsNullOrWhiteSpace(def.Entrance))
            {
                var er = new VisualElement { style = { marginTop = 6 } }; er.AddToClassList("ze-row");
                er.Add(new Label("入口：" + def.Entrance) { enableRichText = false, style = { flexGrow = 1, fontSize = 11, opacity = 0.78f, whiteSpace = WhiteSpace.Normal } });
                er.Add(ZeTheme.CreateButton("复制入口", () => { EditorGUIUtility.systemCopyBuffer = def.Entrance; message = "已复制入口命令。"; RenderAll(); }, ZeButtonVariant.Ghost, true));
                ctrl.Add(er);
            }
            _detailHost.Add(ctrl);

            var adopt = new ZeSectionCard("正式采用与清理", ZeCategory.Resource, ZeIconType.None, true, false);
            var ar = new VisualElement(); ar.AddToClassList("ze-row"); ar.AddToClassList("ze-row--wrap");
            var p1 = ZeTheme.CreateButton("查看本项采用清单", () => { plan = PreviewAdoptionPlan.Describe(new[] { entry }); RenderAll(); }, ZeButtonVariant.Secondary, true); p1.style.marginRight = 6;
            var p2 = ZeTheme.CreateButton("复制当前列表采用清单", () => { EditorGUIUtility.systemCopyBuffer = PreviewAdoptionPlan.Describe(visible); message = $"已复制当前列表 {visible.Length} 项的采用清单。"; RenderAll(); }, ZeButtonVariant.Ghost, true);
            ar.Add(p1); ar.Add(p2); adopt.Add(ar);
            if (!string.IsNullOrEmpty(plan)) adopt.Add(new Label(plan) { enableRichText = false, style = { fontSize = 11, whiteSpace = WhiteSpace.Normal, marginTop = 6 } });
            adopt.Add(new Label("这里只检查和展示接入边界；不修改正式引用、源码或版本计划。") { style = { fontSize = 11, opacity = 0.65f, marginTop = 4, whiteSpace = WhiteSpace.Normal } });
            _detailHost.Add(adopt);

            if (!string.IsNullOrEmpty(message)) _detailHost.Add(new ZeNoticeBanner(message, null, ZeTone.Info));
        }

        private static string[] BuildFilterLabels(IReadOnlyList<PreviewRegistration> all, FeatureGateInventorySnapshot s) => new[]
        {
            $"全部 {all.Count}", $"默认关闭 {s.ClosedInProductionCount}", $"开发中 {s.InDevelopmentCount}",
            $"待发布 {s.DisabledByDefaultCount}", $"已发布 {s.ReleasedCount}", $"本次已开 {s.SessionEnabledGateCount}"
        };

        private void ClearTransient() { selectionId = null; message = null; plan = null; }

        private async void Apply(string action, string id, string candidate)
        {
            try { message = await controller.ExecuteAsync(action, id, candidate, PreviewOrigin.Dashboard); }
            catch (Exception err) { message = "操作未成功，已请求清理：" + err.Message; }
            finally { RenderAll(); if (_ctx?.Owner) _ctx.RequestRepaint(); }
        }
    }
}
