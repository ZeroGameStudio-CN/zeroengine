using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;
using ZeroEngine.Festival.Unity;

namespace ZeroEngine.Festival.Editor
{
    [EditorWorkspacePanelProvider("zeroengine.festival")]
    public sealed class FestivalWorkspacePanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId)
        {
            return string.Equals(panelId, "festival-studio", StringComparison.Ordinal)
                ? new FestivalWorkspacePanel()
                : null;
        }
    }

    /// <summary>
    /// Embedded workspace panel hosted inside ZGS > 工作台 (ZeroEngine Dashboard).
    /// Provides EditMode/PlayMode non-destructive preview, annual Gregorian/Lunar schedule inspection,
    /// and active scene/prefab mount-point validation.
    /// </summary>
    internal sealed class FestivalWorkspacePanel : IEditorWorkspacePanel
    {
        private Vector2 _scroll;
        private int _activeTab;
        private string _dateInput = DateTime.Today.ToString("yyyy-MM-dd");
        private int _inspectYear = DateTime.Today.Year;
        private FestivalYearReport _yearReport;
        private List<FestivalValidationIssue> _validationIssues;
        private string _statusMessage;

        public float RefreshInterval => 0.5f;

        public void Activate(EditorWorkspacePanelContext context)
        {
            FestivalEditorPreviewController.OnPreviewStateChanged += HandlePreviewChanged;
            RefreshYearReport();
        }

        public void Deactivate()
        {
            FestivalEditorPreviewController.OnPreviewStateChanged -= HandlePreviewChanged;
        }

        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }

        public void Dispose()
        {
            FestivalEditorPreviewController.OnPreviewStateChanged -= HandlePreviewChanged;
        }

        private void HandlePreviewChanged()
        {
            _statusMessage = null;
        }

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            FestivalCatalogAsset catalog = FestivalEditorPreviewController.GetOrFindCatalog();

            EditorUiGUILayout.Header(
                "节日氛围与无损预览",
                "ZeroEngine.Festival · 独立预制体按需挂载 / 公历与农历排期 / EditMode & PlayMode 实时预览",
                Application.isPlaying ? "当前模式：PlayMode（实时热切换）" : "当前模式：EditMode（无损预览 + 保存前自动还原）");

            EditorGUILayout.Space(6);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var picked = (FestivalCatalogAsset)EditorGUILayout.ObjectField("节日目录 (Catalog)", catalog, typeof(FestivalCatalogAsset), false);
                if (EditorGUI.EndChangeCheck())
                {
                    FestivalEditorPreviewController.SetCatalog(picked);
                    catalog = picked;
                    RefreshYearReport();
                }

                if (GUILayout.Button("刷新", GUILayout.Width(58)))
                {
                    RefreshYearReport();
                    _validationIssues = FestivalEditorPreviewController.ValidateCurrentStage(catalog);
                }
            }

            EditorGUILayout.Space(4);
            _activeTab = GUILayout.Toolbar(_activeTab, new[] { "实时预览", "全年排期与冲突", "当前场景/Prefab 巡检" });
            EditorGUILayout.Space(6);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            switch (_activeTab)
            {
                case 0:
                    DrawPreviewTab(catalog);
                    break;
                case 1:
                    DrawCalendarTab(catalog);
                    break;
                case 2:
                    DrawValidationTab(catalog);
                    break;
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawPreviewTab(FestivalCatalogAsset catalog)
        {
            FestivalSnapshot current = Application.isPlaying
                ? FestivalRuntime.Current
                : FestivalEditorPreviewController.EditPreviewSnapshot;

            using (EditorUiGUILayout.Section("当前状态"))
            {
                if (Application.isPlaying)
                {
                    string primary = current != null && current.HasActiveFestival
                        ? $"{current.PrimaryFestival.DisplayName} ({current.PrimaryFestivalId})"
                        : "无活动节日（原版氛围）";
                    string clockInfo = current != null
                        ? $" · 时钟 {current.ClockSource}/{current.ClockTrust}"
                        : string.Empty;
                    EditorUiStatus status = current != null && current.IsClockTampered && !current.IsDebugOverride
                        ? EditorUiStatus.Warning
                        : (current != null && current.HasActiveFestival ? EditorUiStatus.Success : EditorUiStatus.Neutral);
                    EditorUiGUILayout.StatusLabel(
                        $"PlayMode 生效中：{primary} · 日期 {current?.EvaluatedDate:yyyy-MM-dd} · 偏好 {current?.PreferenceMode}{clockInfo}" +
                        (current != null && current.IsDebugOverride ? " [调试覆盖]" : string.Empty),
                        status);
                }
                else if (FestivalEditorPreviewController.IsEditPreviewActive && current != null)
                {
                    string primary = current.HasActiveFestival
                        ? $"{current.PrimaryFestival.DisplayName} ({current.PrimaryFestivalId})"
                        : "无活动节日（模拟日期非节期）";
                    EditorUiGUILayout.StatusLabel(
                        $"EditMode 预览中：{primary} · 影响目标 {FestivalEditorPreviewController.ActivePreviewTargetCount} 个（保存时自动还原）",
                        EditorUiStatus.InProgress);
                }
                else
                {
                    EditorUiGUILayout.StatusLabel("EditMode 未开启预览（显示原始场景/Prefab 状态）", EditorUiStatus.Neutral);
                }
            }

            EditorGUILayout.Space(6);

            using (EditorUiGUILayout.Section("一键切换节日预览", "点击下方按钮即可实时切换装饰与挂载预制体，无需重启。"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button(Application.isPlaying ? "恢复自动" : "停止预览（还原原状）", GUILayout.Height(26)))
                    {
                        FestivalEditorPreviewController.ClearPreview();
                        _statusMessage = Application.isPlaying ? "已清除 PlayMode 覆盖，恢复正常判定。" : "已停止 EditMode 预览并还原所有目标。";
                    }

                    if (Application.isPlaying && GUILayout.Button("强制无节日（原版）", GUILayout.Height(26)))
                    {
                        FestivalEditorPreviewController.PreviewNone();
                        _statusMessage = "已强制关闭当前 PlayMode 的所有节日表现。";
                    }
                }

                EditorGUILayout.Space(4);
                if (catalog == null || catalog.Festivals == null || catalog.Festivals.Count == 0)
                {
                    EditorUiGUILayout.EmptyState("请先指定一个包含 FestivalDefinitionAsset 的 FestivalCatalogAsset。");
                }
                else
                {
                    int perRow = 3;
                    int count = catalog.Festivals.Count;
                    for (int i = 0; i < count; i += perRow)
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            for (int j = 0; j < perRow && i + j < count; j++)
                            {
                                FestivalDefinitionAsset def = catalog.Festivals[i + j];
                                if (def == null) continue;
                                bool selected = current != null && current.IsPrimary(def.FestivalId);
                                string label = selected ? $"● {def.DisplayName}" : def.DisplayName;
                                if (GUILayout.Button(label, GUILayout.Height(28)))
                                {
                                    FestivalEditorPreviewController.PreviewFestival(def.FestivalId, catalog);
                                    _statusMessage = $"正在预览：{def.DisplayName} ({def.FestivalId})";
                                }
                            }
                        }
                    }
                }
            }

            EditorGUILayout.Space(6);

            using (EditorUiGUILayout.Section("按模拟日期预览", "输入任意公历日期（YYYY-MM-DD），验证公历与农历规则的真实命中结果。"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _dateInput = EditorGUILayout.TextField("模拟日期", _dateInput);
                    if (GUILayout.Button("应用日期", GUILayout.Width(90)))
                    {
                        if (FestivalEditorPreviewController.TryParseIsoDate(_dateInput, out var parsed))
                        {
                            FestivalEditorPreviewController.PreviewDate(parsed, catalog);
                            _statusMessage = $"已按模拟日期 {parsed:yyyy-MM-dd} 刷新预览。";
                        }
                        else
                        {
                            _statusMessage = "日期格式错误，请使用 YYYY-MM-DD（例如 2026-12-25 或 2027-02-06）。";
                        }
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("2026 圣诞 (12-25)")) ApplyQuickDate("2026-12-25", catalog);
                    if (GUILayout.Button("2027 除夕 (02-05)")) ApplyQuickDate("2027-02-05", catalog);
                    if (GUILayout.Button("2027 春节 (02-06)")) ApplyQuickDate("2027-02-06", catalog);
                    if (GUILayout.Button("2027 中秋 (09-15)")) ApplyQuickDate("2027-09-15", catalog);
                }
            }

            EditorGUILayout.Space(6);

            using (EditorUiGUILayout.Section("PlayMode 启动预设（仅本机 EditorPrefs）", "不影响正式包和玩家存档，方便反复进游戏验收指定节日。"))
            {
                string startupId = FestivalEditorPreviewController.StartupPlayModeFestivalId;
                var options = new List<string> { "（不覆盖，按真实时钟）" };
                var ids = new List<string> { string.Empty };
                int selectedIndex = 0;

                if (catalog != null && catalog.Festivals != null)
                {
                    for (int i = 0; i < catalog.Festivals.Count; i++)
                    {
                        var def = catalog.Festivals[i];
                        if (def == null) continue;
                        ids.Add(def.FestivalId);
                        options.Add($"{def.DisplayName} ({def.FestivalId})");
                        if (string.Equals(def.FestivalId, startupId, StringComparison.OrdinalIgnoreCase))
                            selectedIndex = ids.Count - 1;
                    }
                }

                EditorGUI.BeginChangeCheck();
                int nextIdx = EditorGUILayout.Popup("下次进入 PlayMode 自动预览", selectedIndex, options.ToArray());
                if (EditorGUI.EndChangeCheck() && nextIdx >= 0 && nextIdx < ids.Count)
                    FestivalEditorPreviewController.StartupPlayModeFestivalId = ids[nextIdx];
            }

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.HelpBox(_statusMessage, MessageType.Info);
            }
        }

        private void ApplyQuickDate(string isoDate, FestivalCatalogAsset catalog)
        {
            _dateInput = isoDate;
            if (FestivalEditorPreviewController.TryParseIsoDate(isoDate, out var parsed))
            {
                FestivalEditorPreviewController.PreviewDate(parsed, catalog);
                _statusMessage = $"已按模拟日期 {parsed:yyyy-MM-dd} 刷新预览。";
            }
        }

        private void DrawCalendarTab(FestivalCatalogAsset catalog)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("◀", GUILayout.Width(30)))
                {
                    _inspectYear = Mathf.Clamp(_inspectYear - 1, ChineseLunarCalendarTable.MinLunarYear, ChineseLunarCalendarTable.MaxLunarYear);
                    RefreshYearReport();
                }

                EditorGUI.BeginChangeCheck();
                _inspectYear = EditorGUILayout.IntField("查询年份", _inspectYear);
                if (EditorGUI.EndChangeCheck())
                {
                    _inspectYear = Mathf.Clamp(_inspectYear, ChineseLunarCalendarTable.MinLunarYear, ChineseLunarCalendarTable.MaxLunarYear);
                    RefreshYearReport();
                }

                if (GUILayout.Button("▶", GUILayout.Width(30)))
                {
                    _inspectYear = Mathf.Clamp(_inspectYear + 1, ChineseLunarCalendarTable.MinLunarYear, ChineseLunarCalendarTable.MaxLunarYear);
                    RefreshYearReport();
                }

                if (GUILayout.Button("重新计算", GUILayout.Width(80)))
                    RefreshYearReport();
            }

            if (_yearReport == null)
                RefreshYearReport();

            EditorGUILayout.Space(4);
            using (EditorUiGUILayout.Section($"{_inspectYear} 年排期列表"))
            {
                if (_yearReport == null || _yearReport.Entries.Count == 0)
                {
                    EditorUiGUILayout.EmptyState("该年份没有命中任何节日规则。");
                }
                else
                {
                    for (int i = 0; i < _yearReport.Entries.Count; i++)
                    {
                        var entry = _yearReport.Entries[i];
                        using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                        {
                            string peakText = entry.Occurrence.PeakDate.HasValue
                                ? $"正日 {entry.Occurrence.PeakDate.Value:MM-dd}"
                                : "无正日";
                            EditorGUILayout.LabelField(
                                $"{entry.DisplayName} ({entry.FestivalId}) · 优先级 {entry.Priority}",
                                EditorStyles.boldLabel,
                                GUILayout.Width(250));
                            EditorGUILayout.LabelField(
                                $"{entry.Occurrence.StartDate:yyyy-MM-dd} ~ {entry.Occurrence.EndDate:yyyy-MM-dd}（{peakText}）");

                            if (GUILayout.Button("预览此日", GUILayout.Width(72)))
                            {
                                DateTime targetDate = entry.Occurrence.PeakDate ?? entry.Occurrence.StartDate;
                                _dateInput = targetDate.ToString("yyyy-MM-dd");
                                FestivalEditorPreviewController.PreviewDate(targetDate, catalog);
                            }
                        }
                    }
                }
            }

            EditorGUILayout.Space(6);
            using (EditorUiGUILayout.Section("重叠冲突与优先级仲裁"))
            {
                if (_yearReport == null || _yearReport.Overlaps.Count == 0)
                {
                    EditorUiGUILayout.StatusLabel("本年度无节日重叠冲突。", EditorUiStatus.Success);
                }
                else
                {
                    for (int i = 0; i < _yearReport.Overlaps.Count; i++)
                    {
                        var c = _yearReport.Overlaps[i];
                        EditorGUILayout.HelpBox(
                            $"{c.OverlapStart:yyyy-MM-dd} ~ {c.OverlapEnd:yyyy-MM-dd}：{c.WinnerId} 与 {c.OtherId} 重叠，主控由 {c.WinnerId} 胜出。",
                            MessageType.Warning);
                    }
                }
            }
        }

        private void DrawValidationTab(FestivalCatalogAsset catalog)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("扫描当前场景 / Prefab 挂点", GUILayout.Height(26)))
                    _validationIssues = FestivalEditorPreviewController.ValidateCurrentStage(catalog);
            }

            var targets = new List<IFestivalPreviewTarget>();
            FestivalEditorPreviewController.CollectCurrentTargets(targets);

            EditorGUILayout.Space(4);
            using (EditorUiGUILayout.Section($"当前已发现节日组件（{targets.Count}）"))
            {
                if (targets.Count == 0)
                {
                    EditorUiGUILayout.EmptyState("当前打开的场景或 Prefab 中没有 FestivalMountPoint / FestivalActiveToggle / FestivalVisualSwap 组件。");
                }
                else
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        if (targets[i] is Component comp && comp != null)
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                EditorGUILayout.LabelField($"{comp.name}  [{comp.GetType().Name}]");
                                if (GUILayout.Button("定位", GUILayout.Width(52)))
                                {
                                    Selection.activeObject = comp.gameObject;
                                    EditorGUIUtility.PingObject(comp.gameObject);
                                }
                            }
                        }
                    }
                }
            }

            if (_validationIssues != null)
            {
                EditorGUILayout.Space(6);
                using (EditorUiGUILayout.Section($"巡检结果（{_validationIssues.Count} 条）"))
                {
                    if (_validationIssues.Count == 0)
                    {
                        EditorUiGUILayout.StatusLabel("全部节日组件配置正常，无缺失引用或未知节日 ID。", EditorUiStatus.Success);
                    }
                    else
                    {
                        for (int i = 0; i < _validationIssues.Count; i++)
                        {
                            var issue = _validationIssues[i];
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                MessageType mt = issue.Severity == FestivalValidationSeverity.Error
                                    ? MessageType.Error
                                    : (issue.Severity == FestivalValidationSeverity.Warning ? MessageType.Warning : MessageType.Info);
                                EditorGUILayout.HelpBox(issue.Message, mt);
                                if (issue.Context != null && GUILayout.Button("定位", GUILayout.Width(48), GUILayout.Height(36)))
                                {
                                    Selection.activeObject = issue.Context;
                                    EditorGUIUtility.PingObject(issue.Context);
                                }
                            }
                        }
                    }
                }
            }
        }

        private void RefreshYearReport()
        {
            _yearReport = FestivalEditorPreviewController.InspectYear(_inspectYear);
        }
    }
}
