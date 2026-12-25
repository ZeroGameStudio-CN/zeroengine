using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ZeroEngine.Preview
{
    /// <summary>
    /// Read-only filter modes for inspecting registered feature gates and legacy previews.
    /// </summary>
    public enum FeatureGateFilterMode
    {
        All = 0,
        ClosedInProduction = 1,
        InDevelopment = 2,
        DisabledByDefault = 3,
        Released = 4,
        SessionActive = 5
    }

    /// <summary>
    /// Immutable read-only inventory snapshot answering how many declarative feature gates exist,
    /// how many remain default-off in production builds, and how many are enabled in the current session.
    /// </summary>
    public sealed class FeatureGateInventorySnapshot
    {
        private readonly HashSet<string> enabledAtCapture = new(StringComparer.OrdinalIgnoreCase);
        public bool WasEnabled(string gateId) => gateId != null && enabledAtCapture.Contains(gateId);

        public int TotalRegistrations { get; }
        public int DeclaredGateCount { get; }
        public int InDevelopmentCount { get; }
        public int DisabledByDefaultCount { get; }
        public int ReleasedCount { get; }
        public int SessionEnabledGateCount { get; }
        public int ClosedInProductionCount => InDevelopmentCount + DisabledByDefaultCount;
        public int LegacyPreviewCount => TotalRegistrations - DeclaredGateCount;
        public IReadOnlyList<FeatureGateDescriptor> ClosedInProductionGates { get; }
        public IReadOnlyList<FeatureGateDescriptor> AllDeclaredGates { get; }

        public FeatureGateInventorySnapshot(
            int totalRegistrations,
            IReadOnlyList<FeatureGateDescriptor> allDeclaredGates,
            int sessionEnabledGateCount)
            : this(totalRegistrations, allDeclaredGates, (int?)sessionEnabledGateCount) { }

        internal FeatureGateInventorySnapshot(int totalRegistrations, IReadOnlyList<FeatureGateDescriptor> allDeclaredGates)
            : this(totalRegistrations, allDeclaredGates, null) { }

        private FeatureGateInventorySnapshot(
            int totalRegistrations, IReadOnlyList<FeatureGateDescriptor> allDeclaredGates, int? sessionEnabledGateCount)
        {
            if (totalRegistrations < 0) throw new ArgumentOutOfRangeException(nameof(totalRegistrations));
            AllDeclaredGates = Array.AsReadOnly(allDeclaredGates?.ToArray() ?? Array.Empty<FeatureGateDescriptor>());
            if (totalRegistrations < AllDeclaredGates.Count)
                throw new ArgumentOutOfRangeException(nameof(totalRegistrations));

            TotalRegistrations = totalRegistrations;
            DeclaredGateCount = AllDeclaredGates.Count;

            int inDev = 0;
            int dark = 0;
            int released = 0;
            var closed = new List<FeatureGateDescriptor>();
            foreach (var gate in AllDeclaredGates)
            {
                if (FeatureGateRuntime.IsEnabled(gate.Id)) enabledAtCapture.Add(gate.Id);
                switch (gate.Stage)
                {
                    case FeatureReleaseStage.InDevelopment:
                        inDev++;
                        closed.Add(gate);
                        break;
                    case FeatureReleaseStage.DisabledByDefault:
                        dark++;
                        closed.Add(gate);
                        break;
                    case FeatureReleaseStage.Released:
                        released++;
                        break;
                }
            }

            SessionEnabledGateCount = Math.Max(0, sessionEnabledGateCount ?? enabledAtCapture.Count);
            InDevelopmentCount = inDev;
            DisabledByDefaultCount = dark;
            ReleasedCount = released;
            ClosedInProductionGates = Array.AsReadOnly(closed.ToArray());
        }

        public string FormatHeadline()
        {
            if (DeclaredGateCount == 0)
            {
                return LegacyPreviewCount > 0
                    ? $"声明式新功能门控：0 项（旧预览入口：{LegacyPreviewCount} 项）"
                    : "声明式新功能门控：0 项";
            }

            string core = $"默认关闭的新功能：{ClosedInProductionCount} 项（开发中 {InDevelopmentCount} / 待发布关闭 {DisabledByDefaultCount}）｜已发布门控：{ReleasedCount} 项｜本次已开启：{SessionEnabledGateCount} 项";
            return LegacyPreviewCount > 0 ? core + $"｜旧预览：{LegacyPreviewCount} 项" : core;
        }

        public string FormatClosedList()
        {
            if (ClosedInProductionGates.Count == 0)
                return "当前没有处于默认关闭状态的声明式功能门控。";

            var sb = new StringBuilder();
            sb.AppendLine($"默认关闭的新功能清单（共 {ClosedInProductionGates.Count} 项）：");
            foreach (var gate in ClosedInProductionGates)
            {
                string current = WasEnabled(gate.Id) ? "开" : "关";
                string roots = gate.DevelopmentAssetRoots.Count > 0
                    ? $"，隔离目录 {gate.DevelopmentAssetRoots.Count} 个"
                    : string.Empty;
                sb.Append("- [").Append(gate.Id).Append("] ")
                    .Append(gate.Title)
                    .Append("（").Append(gate.StageLabel)
                    .Append("，当前：").Append(current)
                    .Append(roots).AppendLine("）");
            }
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Pure read-only inventory, filtering and display formatting helpers for declarative feature gates.
    /// </summary>
    public static class FeatureGateInventory
    {
        public static FeatureGateInventorySnapshot Summarize(IEnumerable<PreviewRegistration> registrations)
        {
            var items = registrations ?? Array.Empty<PreviewRegistration>();
            var declared = new List<FeatureGateDescriptor>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = 0;

            foreach (var entry in items)
            {
                if (entry == null) continue;
                count++;
                if (!FeatureGateRuntime.TryGet(entry.Definition.Id, out var gate)) continue;
                if (!seenIds.Add(gate.Id)) continue;
                declared.Add(gate);
            }

            declared.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.Ordinal));
            return new FeatureGateInventorySnapshot(count, declared);
        }

        public static FeatureGateInventorySnapshot Summarize(IEnumerable<FeatureGateDescriptor> descriptors)
        {
            var unique = new Dictionary<string, FeatureGateDescriptor>(StringComparer.OrdinalIgnoreCase);
            foreach (var gate in descriptors ?? Array.Empty<FeatureGateDescriptor>())
            {
                if (gate == null) continue;
                unique[gate.Id] = gate;
            }

            var ordered = unique.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToArray();
            return new FeatureGateInventorySnapshot(ordered.Length, ordered);
        }

        public static IReadOnlyList<PreviewRegistration> Filter(
            IEnumerable<PreviewRegistration> registrations,
            FeatureGateFilterMode mode)
        {
            return Filter(registrations, mode, null);
        }

        public static IReadOnlyList<PreviewRegistration> Filter(
            IEnumerable<PreviewRegistration> registrations,
            FeatureGateFilterMode mode,
            string searchQuery)
        {
            var items = (registrations ?? Array.Empty<PreviewRegistration>()).Where(r => r != null);
            string query = string.IsNullOrWhiteSpace(searchQuery) ? null : searchQuery.Trim();
            var filtered = new List<PreviewRegistration>();

            foreach (var entry in items)
            {
                bool hasGate = FeatureGateRuntime.TryGet(entry.Definition.Id, out var gate);
                if (mode != FeatureGateFilterMode.All)
                {
                    if (!hasGate) continue;
                    bool matchMode = mode switch
                    {
                        FeatureGateFilterMode.ClosedInProduction => !gate.ProductionEnabled,
                        FeatureGateFilterMode.InDevelopment => gate.Stage == FeatureReleaseStage.InDevelopment,
                        FeatureGateFilterMode.DisabledByDefault => gate.Stage == FeatureReleaseStage.DisabledByDefault,
                        FeatureGateFilterMode.Released => gate.Stage == FeatureReleaseStage.Released,
                        FeatureGateFilterMode.SessionActive => FeatureGateRuntime.IsEnabled(gate.Id),
                        _ => true
                    };
                    if (!matchMode) continue;
                }

                if (query != null && !MatchesSearch(entry, hasGate ? gate : null, query))
                    continue;

                filtered.Add(entry);
            }

            return Array.AsReadOnly(filtered.ToArray());
        }

        private static bool MatchesSearch(PreviewRegistration entry, FeatureGateDescriptor gate, string query)
        {
            var def = entry.Definition;
            if (ContainsIgnoreCase(def.Id, query)
                || ContainsIgnoreCase(def.Title, query)
                || ContainsIgnoreCase(def.Group, query)
                || ContainsIgnoreCase(def.Rule, query)
                || ContainsIgnoreCase(def.Entrance, query))
            {
                return true;
            }

            if (gate != null)
            {
                if (ContainsIgnoreCase(gate.StageLabel, query))
                    return true;
                foreach (string root in gate.DevelopmentAssetRoots)
                {
                    if (ContainsIgnoreCase(root, query))
                        return true;
                }
            }

            return false;
        }

        private static bool ContainsIgnoreCase(string text, string query) =>
            !string.IsNullOrEmpty(text) && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        public static string ShortModeLabel(PreviewMode mode) => mode switch
        {
            PreviewMode.Toggle => "旧开关",
            PreviewMode.Selection => "旧候选",
            PreviewMode.Information => "专用入口",
            _ => "预览"
        };

        public static string ShortStageLabel(FeatureReleaseStage stage) => stage switch
        {
            FeatureReleaseStage.InDevelopment => "开发中",
            FeatureReleaseStage.DisabledByDefault => "待发布",
            FeatureReleaseStage.Released => "已发布",
            _ => "未知"
        };

        public static string FormatEntryLabel(PreviewRegistration entry)
        {
            if (entry == null) return string.Empty;
            if (!FeatureGateRuntime.TryGet(entry.Definition.Id, out var gate))
                return entry.Definition.Title;

            string state = FeatureGateRuntime.IsEnabled(gate.Id) ? "开" : "关";
            return $"[{state}·{ShortStageLabel(gate.Stage)}] {entry.Definition.Title} ({gate.Id})";
        }
    }
}
