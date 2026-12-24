using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZGS.DataToolkit.Editor
{
    /// <summary>
    /// Reusable Precision Studio diagnostics &amp; inspector coverage table built on <see cref="ZeVirtualTable{T}"/>.
    /// Hosted both as an inline drawer inside <see cref="DataToolkitWorkspaceView"/> and inside <see cref="DataToolkitDiagnosticsWindow"/>.
    /// </summary>
    internal sealed class DataToolkitDiagnosticsView : VisualElement
    {
        private readonly VisualElement metricsHost;
        private readonly ZeSearchBar searchBar;
        private readonly ZeVirtualTable<DataToolkitTypeCoverageInfo> table;
        private readonly Button closeButton;

        private DataToolkitContext context;
        private IReadOnlyList<IDataToolkitAssetInspectorProvider> providers = Array.Empty<IDataToolkitAssetInspectorProvider>();
        private DataToolkitDiagnosticsReport report;
        private string query = string.Empty;
        private DataToolkitInspectorCoverageLevel? levelFilter;

        public event Action<Type> TypeSelected;
        public event Action CloseRequested;

        public DataToolkitDiagnosticsReport CurrentReport => report;

        public DataToolkitDiagnosticsView(bool showCloseButton)
        {
            AddToClassList("ze-dt-diag");

            var topRow = new VisualElement();
            topRow.AddToClassList("ze-dt-diag__top");

            metricsHost = new VisualElement();
            metricsHost.AddToClassList("ze-dt-diag__metrics");
            topRow.Add(metricsHost);

            var actions = new VisualElement();
            actions.style.flexDirection = FlexDirection.Row;
            actions.style.alignItems = Align.Center;

            var refreshBtn = ZeTheme.CreateButton("刷新诊断", () => Refresh(clearCaches: true), ZeButtonVariant.Secondary, small: true);
            actions.Add(refreshBtn);

            if (showCloseButton)
            {
                closeButton = ZeTheme.CreateButton("收起", () => CloseRequested?.Invoke(), ZeButtonVariant.Ghost, small: true);
                actions.Add(closeButton);
            }

            topRow.Add(actions);
            Add(topRow);

            var controlsRow = new VisualElement();
            controlsRow.AddToClassList("ze-dt-diag__controls");
            searchBar = new ZeSearchBar("筛选类型、样本路径或原因…");
            searchBar.QueryChanged += q =>
            {
                query = q ?? string.Empty;
                ApplyFilters();
            };
            searchBar.AddFilterChip("all", "全部", initialActive: true);
            searchBar.AddFilterChip("first", "专用检查器");
            searchBar.AddFilterChip("safe", "安全预览");
            searchBar.AddFilterChip("native", "原生回退");
            searchBar.AddFilterChip("empty", "无资产");
            searchBar.AddFilterChip("unsupported", "异常");
            searchBar.FilterChipToggled += OnFilterChipToggled;
            controlsRow.Add(searchBar);
            Add(controlsRow);

            var columns = new[]
            {
                new ZeTableColumn<DataToolkitTypeCoverageInfo>(
                    "type", "数据类型", row => row.TypeName, width: 180f),
                new ZeTableColumn<DataToolkitTypeCoverageInfo>(
                    "count", "资产数", row => row.AssetCount.ToString(), width: 64f, rightAlign: true,
                    comparer: (a, b) => a.AssetCount.CompareTo(b.AssetCount)),
                new ZeTableColumn<DataToolkitTypeCoverageInfo>(
                    "coverage", "检查器覆盖", row => FormatCoverageLabel(row.CoverageLevel), width: 112f,
                    comparer: (a, b) => a.CoverageLevel.CompareTo(b.CoverageLevel),
                    makeCell: () =>
                    {
                        var wrap = new VisualElement();
                        wrap.style.justifyContent = Justify.Center;
                        wrap.style.paddingLeft = 4;
                        wrap.Add(ZeTheme.CreateBadge(string.Empty, ZeTone.Neutral));
                        return wrap;
                    },
                    bindCell: (cell, row) =>
                    {
                        var badge = cell.Q<Label>();
                        if (badge == null) return;
                        badge.text = FormatCoverageLabel(row.CoverageLevel);
                        ApplyCoverageTone(badge, row.CoverageLevel);
                    }),
                new ZeTableColumn<DataToolkitTypeCoverageInfo>(
                    "reason", "判定依据 / 样本路径",
                    row => string.IsNullOrEmpty(row.SampleAssetPath) ? row.Reason : $"{row.Reason}  ·  {row.SampleAssetPath}",
                    flexGrow: 2f, muted: true)
            };

            table = new ZeVirtualTable<DataToolkitTypeCoverageInfo>(
                columns,
                rowHeight: 28f,
                emptyTitle: "暂无匹配的诊断项",
                emptyMessage: "调整筛选条件或刷新索引。");
            table.ItemActivated += row =>
            {
                if (row?.Type != null)
                    TypeSelected?.Invoke(row.Type);
            };
            table.SelectionChanged += row =>
            {
                if (row?.Type != null)
                    TypeSelected?.Invoke(row.Type);
            };
            Add(table);
        }

        public void Bind(
            DataToolkitContext nextContext,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> inspectorProviders,
            bool refreshImmediately = true)
        {
            context = nextContext;
            providers = inspectorProviders ?? Array.Empty<IDataToolkitAssetInspectorProvider>();
            if (refreshImmediately)
                Refresh(clearCaches: false);
        }

        public void Refresh(bool clearCaches)
        {
            if (context == null)
                return;

            if (clearCaches)
            {
                ManageableDataTypeDiscovery.ClearCache();
                AssetDiscoveryService.ClearCaches();
            }

            report = DataToolkitDiagnosticsService.BuildReport(context, providers);
            RebuildMetrics();
            ApplyFilters();
        }

        public void RefreshAffectedTypes(IReadOnlyCollection<Type> affectedTypes)
        {
            if (context == null)
                return;

            if (report == null || affectedTypes == null)
            {
                Refresh(clearCaches: false);
                return;
            }

            if (affectedTypes.Count == 0)
                return;

            var orderedProviders = (providers ?? Array.Empty<IDataToolkitAssetInspectorProvider>())
                .Where(p => p != null)
                .OrderBy(p => p.Order)
                .ToArray();

            var affectedSet = new HashSet<Type>(affectedTypes);
            var updatedRows = new List<DataToolkitTypeCoverageInfo>(report.Types.Count);
            bool anyReplaced = false;

            for (int i = 0; i < report.Types.Count; i++)
            {
                var existing = report.Types[i];
                if (existing.Type != null && affectedSet.Remove(existing.Type))
                {
                    updatedRows.Add(DataToolkitDiagnosticsService.EvaluateType(context, orderedProviders, existing.Type));
                    anyReplaced = true;
                }
                else
                {
                    updatedRows.Add(existing);
                }
            }

            if (affectedSet.Count > 0)
            {
                // Newly discovered types not yet in report: fall back to full rebuild.
                Refresh(clearCaches: false);
                return;
            }

            if (!anyReplaced)
                return;

            report = new DataToolkitDiagnosticsReport(context.Settings.ProjectId, updatedRows);
            RebuildMetrics();
            ApplyFilters();
        }

        private void OnFilterChipToggled(string key, bool active)
        {
            if (key == "all" || !active)
            {
                levelFilter = null;
            }
            else
            {
                levelFilter = key switch
                {
                    "first" => DataToolkitInspectorCoverageLevel.FirstClass,
                    "safe" => DataToolkitInspectorCoverageLevel.SafePreview,
                    "native" => DataToolkitInspectorCoverageLevel.NativeInspectorFallback,
                    "empty" => DataToolkitInspectorCoverageLevel.NoAssets,
                    "unsupported" => DataToolkitInspectorCoverageLevel.Unsupported,
                    _ => null
                };
            }

            searchBar.SetFilterChipActive("all", !levelFilter.HasValue, notify: false);
            searchBar.SetFilterChipActive("first", levelFilter == DataToolkitInspectorCoverageLevel.FirstClass, notify: false);
            searchBar.SetFilterChipActive("safe", levelFilter == DataToolkitInspectorCoverageLevel.SafePreview, notify: false);
            searchBar.SetFilterChipActive("native", levelFilter == DataToolkitInspectorCoverageLevel.NativeInspectorFallback, notify: false);
            searchBar.SetFilterChipActive("empty", levelFilter == DataToolkitInspectorCoverageLevel.NoAssets, notify: false);
            searchBar.SetFilterChipActive("unsupported", levelFilter == DataToolkitInspectorCoverageLevel.Unsupported, notify: false);
            ApplyFilters();
        }

        private void RebuildMetrics()
        {
            metricsHost.Clear();
            if (report == null)
                return;

            AddMetric($"类型 {report.TypeCount}", ZeTone.Accent);
            AddMetric($"资产 {report.AssetCount}", ZeTone.Neutral);
            if (report.FirstClassCount > 0)
                AddMetric($"专用 {report.FirstClassCount}", ZeTone.Success);
            if (report.SafePreviewCount > 0)
                AddMetric($"安全预览 {report.SafePreviewCount}", ZeTone.Info);
            if (report.NativeInspectorFallbackCount > 0)
                AddMetric($"原生回退 {report.NativeInspectorFallbackCount}", ZeTone.Neutral);
            if (report.UnsupportedCount > 0)
                AddMetric($"异常 {report.UnsupportedCount}", ZeTone.Danger);
        }

        private void AddMetric(string text, ZeTone tone)
        {
            var badge = ZeTheme.CreateBadge(text, tone);
            badge.AddToClassList("ze-dt-diag__metric");
            metricsHost.Add(badge);
        }

        private void ApplyFilters()
        {
            if (report == null)
            {
                table.SetItems(Array.Empty<DataToolkitTypeCoverageInfo>());
                return;
            }

            string trimmed = (query ?? string.Empty).Trim();
            IEnumerable<DataToolkitTypeCoverageInfo> filtered = report.Types;
            if (levelFilter.HasValue)
                filtered = filtered.Where(r => r.CoverageLevel == levelFilter.Value);
            if (!string.IsNullOrEmpty(trimmed))
            {
                filtered = filtered.Where(r =>
                    (r.TypeName != null && r.TypeName.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (r.SampleAssetPath != null && r.SampleAssetPath.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (r.Reason != null && r.Reason.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            var list = filtered.ToList();
            table.SetItems(list);
            if (!string.IsNullOrEmpty(trimmed) || levelFilter.HasValue)
                searchBar.SetMatchCount(list.Count, report.TypeCount);
            else
                searchBar.ClearMatchCount();
        }

        private static string FormatCoverageLabel(DataToolkitInspectorCoverageLevel level) => level switch
        {
            DataToolkitInspectorCoverageLevel.FirstClass => "专用检查器",
            DataToolkitInspectorCoverageLevel.SafePreview => "安全预览",
            DataToolkitInspectorCoverageLevel.NativeInspectorFallback => "原生回退",
            DataToolkitInspectorCoverageLevel.RawOdinFallback => "Odin 回退",
            DataToolkitInspectorCoverageLevel.NoAssets => "无资产",
            _ => "异常"
        };

        private static void ApplyCoverageTone(Label badge, DataToolkitInspectorCoverageLevel level)
        {
            badge.RemoveFromClassList("ze-badge--accent");
            badge.RemoveFromClassList("ze-badge--info");
            badge.RemoveFromClassList("ze-badge--success");
            badge.RemoveFromClassList("ze-badge--warning");
            badge.RemoveFromClassList("ze-badge--danger");

            switch (level)
            {
                case DataToolkitInspectorCoverageLevel.FirstClass:
                    badge.AddToClassList("ze-badge--success");
                    break;
                case DataToolkitInspectorCoverageLevel.SafePreview:
                    badge.AddToClassList("ze-badge--info");
                    break;
                case DataToolkitInspectorCoverageLevel.NativeInspectorFallback:
                    badge.AddToClassList("ze-badge--accent");
                    break;
                case DataToolkitInspectorCoverageLevel.RawOdinFallback:
                case DataToolkitInspectorCoverageLevel.NoAssets:
                    badge.AddToClassList("ze-badge--warning");
                    break;
                default:
                    badge.AddToClassList("ze-badge--danger");
                    break;
            }
        }
    }
}
