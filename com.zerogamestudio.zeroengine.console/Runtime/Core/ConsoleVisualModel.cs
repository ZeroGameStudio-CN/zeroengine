using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ZeroEngine.Console
{
    public enum ConsoleViewMode { Terminal = 0, Quick = 1, Commands = 2 }
    public enum ConsoleQuickItemAccent { Neutral = 0, Primary = 1, Success = 2, Warning = 3, Danger = 4 }
    public enum ConsoleQuickItemKind { Action = 0, PresetStrip = 1, CommandForm = 2, LiveReadout = 3 }

    public sealed class ConsoleQuickPreset
    {
        public string Label { get; }
        public string CommandLine { get; }
        public string Tooltip { get; }
        public ConsoleQuickItemAccent Accent { get; }
        public bool IsActive { get; }

        public ConsoleQuickPreset(string label, string commandLine,
            ConsoleQuickItemAccent accent = ConsoleQuickItemAccent.Neutral, bool isActive = false, string tooltip = "")
        {
            Label = ConsoleVisualCatalogHelper.RequireText(label, nameof(label), "Preset label");
            CommandLine = ConsoleVisualCatalogHelper.RequireText(commandLine, nameof(commandLine), "Preset command line");
            Accent = accent; IsActive = isActive; Tooltip = tooltip ?? string.Empty;
        }
    }

    public sealed class ConsoleQuickItem
    {
        public ConsoleQuickItemKind Kind { get; private set; }
        public string Label { get; private set; } = string.Empty;
        public string Description { get; private set; } = string.Empty;
        public string Badge { get; private set; } = string.Empty;
        public string CommandLine { get; private set; } = string.Empty;
        public string CommandName { get; private set; } = string.Empty;
        public string SubmitLabel { get; private set; } = "执行";
        public ConsoleQuickItemAccent Accent { get; private set; }
        public bool Enabled { get; private set; } = true;
        public string DisabledReason { get; private set; } = string.Empty;
        public IReadOnlyList<ConsoleQuickPreset> Presets { get; private set; } = Array.Empty<ConsoleQuickPreset>();
        public IReadOnlyList<string> InitialArguments { get; private set; } = Array.Empty<string>();

        private ConsoleQuickItem() { }

        public static ConsoleQuickItem Action(string label, string commandLine, string description = "", string badge = "",
            ConsoleQuickItemAccent accent = ConsoleQuickItemAccent.Neutral, bool enabled = true, string disabledReason = "") =>
            new ConsoleQuickItem
            {
                Kind = ConsoleQuickItemKind.Action,
                Label = ConsoleVisualCatalogHelper.RequireText(label, nameof(label), "Action label"),
                CommandLine = ConsoleVisualCatalogHelper.RequireText(commandLine, nameof(commandLine), "Action command line"),
                Description = description ?? string.Empty, Badge = badge ?? string.Empty,
                Accent = accent, Enabled = enabled, DisabledReason = disabledReason ?? string.Empty
            };

        public static ConsoleQuickItem PresetStrip(string label, IEnumerable<ConsoleQuickPreset> presets, string description = "")
        {
            var items = (presets ?? Array.Empty<ConsoleQuickPreset>()).Where(p => p != null).ToArray();
            return new ConsoleQuickItem
            {
                Kind = ConsoleQuickItemKind.PresetStrip, Label = (label ?? string.Empty).Trim(),
                Description = description ?? string.Empty, Enabled = items.Length > 0,
                Presets = new ReadOnlyCollection<ConsoleQuickPreset>(items)
            };
        }

        public static ConsoleQuickItem CommandForm(string label, string commandName, string description = "",
            IEnumerable<string> initialArguments = null, string submitLabel = "执行",
            ConsoleQuickItemAccent accent = ConsoleQuickItemAccent.Primary) =>
            new ConsoleQuickItem
            {
                Kind = ConsoleQuickItemKind.CommandForm,
                Label = ConsoleVisualCatalogHelper.RequireText(label, nameof(label), "Form label"),
                CommandName = ConsoleVisualCatalogHelper.RequireText(commandName, nameof(commandName), "Command name"),
                Description = description ?? string.Empty,
                SubmitLabel = string.IsNullOrWhiteSpace(submitLabel) ? "执行" : submitLabel.Trim(),
                Accent = accent,
                InitialArguments = new ReadOnlyCollection<string>((initialArguments ?? Array.Empty<string>()).Select(v => v ?? string.Empty).ToArray())
            };

        public static ConsoleQuickItem LiveReadout(string label, string value, ConsoleQuickItemAccent accent = ConsoleQuickItemAccent.Neutral) =>
            new ConsoleQuickItem { Kind = ConsoleQuickItemKind.LiveReadout, Label = (label ?? string.Empty).Trim(), Description = value ?? string.Empty, SubmitLabel = string.Empty, Accent = accent };
    }

    public sealed class ConsoleQuickSection
    {
        public string Id { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public int Order { get; }
        public IReadOnlyList<ConsoleQuickItem> StaticItems { get; }
        public Func<ConsoleCaller, IReadOnlyList<ConsoleQuickItem>> DynamicItemsProvider { get; }

        public ConsoleQuickSection(string id, string title, string subtitle = "", int order = 0,
            IEnumerable<ConsoleQuickItem> items = null, Func<ConsoleCaller, IReadOnlyList<ConsoleQuickItem>> dynamicItemsProvider = null)
        {
            Id = ConsoleVisualCatalogHelper.RequireText(id, nameof(id), "Section id");
            Title = ConsoleVisualCatalogHelper.RequireText(title, nameof(title), "Section title");
            Subtitle = subtitle ?? string.Empty; Order = order;
            StaticItems = new ReadOnlyCollection<ConsoleQuickItem>((items ?? Array.Empty<ConsoleQuickItem>()).Where(i => i != null).ToArray());
            DynamicItemsProvider = dynamicItemsProvider;
        }

        public IReadOnlyList<ConsoleQuickItem> ResolveItems(ConsoleCaller caller)
        {
            if (DynamicItemsProvider == null) return StaticItems;
            var dyn = ResolveDynamicItems(caller);
            if (StaticItems.Count == 0) return dyn;
            var list = new List<ConsoleQuickItem>(StaticItems.Count + dyn.Count);
            list.AddRange(StaticItems);
            for (int i = 0; i < dyn.Count; i++) list.Add(dyn[i]);
            return list;
        }

        public IReadOnlyList<ConsoleQuickItem> ResolveDynamicItems(ConsoleCaller caller)
        {
            if (DynamicItemsProvider == null) return Array.Empty<ConsoleQuickItem>();
            var list = new List<ConsoleQuickItem>(8);
            try { var dyn = DynamicItemsProvider(caller); if (dyn != null) for (int i = 0; i < dyn.Count; i++) if (dyn[i] != null) list.Add(dyn[i]); }
            catch (Exception ex) { list.Add(ConsoleQuickItem.LiveReadout("刷新异常", ex.Message, ConsoleQuickItemAccent.Warning)); }
            return list;
        }
    }

    public sealed class ConsoleQuickTab
    {
        public string Id { get; }
        public string Title { get; }
        public string Description { get; }
        public int Order { get; }
        public IReadOnlyList<ConsoleQuickSection> Sections { get; }

        public ConsoleQuickTab(string id, string title, int order = 0, string description = "", IEnumerable<ConsoleQuickSection> sections = null)
        {
            Id = ConsoleVisualCatalogHelper.RequireText(id, nameof(id), "Tab id");
            Title = ConsoleVisualCatalogHelper.RequireText(title, nameof(title), "Tab title");
            Order = order; Description = description ?? string.Empty;
            Sections = new ReadOnlyCollection<ConsoleQuickSection>((sections ?? Array.Empty<ConsoleQuickSection>())
                .Where(s => s != null).OrderBy(s => s.Order).ThenBy(s => s.Id, StringComparer.Ordinal).ToArray());
        }
    }

    public sealed class ConsoleQuickPanelRegistry
    {
        private sealed class Lease : IDisposable
        {
            private ConsoleQuickPanelRegistry owner; private ConsoleQuickTab[] entries;
            public Lease(ConsoleQuickPanelRegistry o, ConsoleQuickTab[] e) { owner = o; entries = e; }
            public void Dispose() { var o = owner; var e = entries; owner = null; entries = null; o?.Remove(e); }
        }

        private readonly object sync = new object();
        private readonly List<ConsoleQuickTab> tabs = new List<ConsoleQuickTab>();
        private ConsoleQuickTab[] snapshot = Array.Empty<ConsoleQuickTab>();
        public long Revision { get; private set; }

        public IDisposable RegisterTab(string module, ConsoleQuickTab tab) =>
            RegisterTabs(module, new[] { tab ?? throw new ArgumentNullException(nameof(tab)) });

        public IDisposable RegisterTabs(string module, IEnumerable<ConsoleQuickTab> newTabs)
        {
            ConsoleVisualCatalogHelper.RequireText(module, nameof(module), "Module identity");
            var items = (newTabs ?? throw new ArgumentNullException(nameof(newTabs))).Where(t => t != null).ToArray();
            if (items.Length == 0) throw new ArgumentException("At least one quick tab is required.", nameof(newTabs));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Length; i++) if (!seen.Add(items[i].Id)) throw new InvalidOperationException("Duplicate quick tab ID: " + items[i].Id);

            lock (sync)
            {
                for (int i = 0; i < tabs.Count; i++) if (seen.Contains(tabs[i].Id)) throw new InvalidOperationException("Quick tab ID is already registered: " + tabs[i].Id);
                tabs.AddRange(items);
                RebuildLocked();
            }
            return new Lease(this, items);
        }

        public IReadOnlyList<ConsoleQuickTab> GetTabs() { lock (sync) return snapshot; }
        private void Remove(ConsoleQuickTab[] entries) { lock (sync) { bool changed = false; for (int i = 0; i < entries.Length; i++) changed |= tabs.Remove(entries[i]); if (changed) RebuildLocked(); } }
        private void RebuildLocked() { snapshot = tabs.OrderBy(t => t.Order).ThenBy(t => t.Id, StringComparer.Ordinal).ToArray(); Revision++; }
    }

    public sealed class ConsoleCommandGroup
    {
        public string Key { get; }
        public string DisplayName { get; }
        public IReadOnlyList<ConsoleCommand> Commands { get; }
        public ConsoleCommandGroup(string key, string displayName, IReadOnlyList<ConsoleCommand> commands)
        {
            Key = key ?? string.Empty; DisplayName = string.IsNullOrEmpty(displayName) ? Key : displayName; Commands = commands ?? Array.Empty<ConsoleCommand>();
        }
    }

    public static class ConsoleVisualCatalogHelper
    {
        private static readonly (string Key, string Label, int Order, string[] Tokens)[] DomainSpecs =
        {
            ("scenario", "场景与路线", 10, new[] { "scenario", "hub" }), ("world", "世界与传送", 20, new[] { "world" }),
            ("nav", "自动寻路", 25, new[] { "nav" }), ("battle", "战斗调试", 30, new[] { "battle", "combat" }),
            ("party", "队伍与角色", 40, new[] { "party", "char" }), ("economy", "道具与经济", 50, new[] { "inv", "item", "equip", "shop", "craft", "gold" }),
            ("environment", "环境与时间", 60, new[] { "env", "time", "weather", "quality", "locale" }), ("narrative", "任务与叙事", 70, new[] { "quest", "fact", "narrative" }),
            ("save", "存档与快照", 80, new[] { "save", "load", "game", "state" }), ("ui", "界面与事件", 90, new[] { "ui", "events" }),
            ("demo", "演示快捷", 95, new[] { "demo" }), ("system", "控制台系统", 100, new[] { "ze" })
        };

        private static readonly Dictionary<string, (string Key, string Label, int Order)> TokenToDomain = BuildDomainMap();

        internal static string RequireText(string value, string paramName, string label) =>
            string.IsNullOrWhiteSpace(value) ? throw new ArgumentException(label + " is required.", paramName) : value.Trim();

        private static Dictionary<string, (string, string, int)> BuildDomainMap()
        {
            var map = new Dictionary<string, (string, string, int)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < DomainSpecs.Length; i++)
            {
                var d = DomainSpecs[i]; var meta = (d.Key, d.Label, d.Order);
                map[d.Key] = meta;
                for (int t = 0; t < d.Tokens.Length; t++) map[d.Tokens[t]] = meta;
            }
            return map;
        }

        public static string ResolveGroupKey(ConsoleCommand command)
        {
            if (command == null) return "other";
            string token = ExtractDomainToken(command.Name);
            if (!string.IsNullOrEmpty(token)) return TokenToDomain.TryGetValue(token, out var m) ? m.Key : token.ToLowerInvariant();
            return string.IsNullOrWhiteSpace(command.Module) ? "other" : command.Module.Trim().ToLowerInvariant();
        }

        public static string GetGroupDisplayName(string groupKey) =>
            string.IsNullOrWhiteSpace(groupKey) ? "其他" : TokenToDomain.TryGetValue(groupKey, out var m) ? m.Label : groupKey;

        public static IReadOnlyList<ConsoleCommandGroup> FilterAndGroup(IReadOnlyList<ConsoleCommand> commands, string query = "")
        {
            if (commands == null || commands.Count == 0) return Array.Empty<ConsoleCommandGroup>();
            string q = (query ?? string.Empty).Trim();
            var buckets = new Dictionary<string, List<(ConsoleCommand Cmd, int Score)>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < commands.Count; i++)
            {
                var cmd = commands[i]; if (cmd == null) continue;
                int score = ScoreMatch(cmd, q); if (score < 0) continue;
                string key = ResolveGroupKey(cmd);
                if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<(ConsoleCommand, int)>();
                list.Add((cmd, score));
            }
            return buckets.OrderBy(kv => TokenToDomain.TryGetValue(kv.Key, out var m) ? m.Order : 200).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new ConsoleCommandGroup(kv.Key, GetGroupDisplayName(kv.Key),
                    kv.Value.OrderBy(x => x.Score).ThenBy(x => x.Cmd.Name, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Cmd.Parameters.Count).Select(x => x.Cmd).ToArray())).ToArray();
        }

        private static int ScoreMatch(ConsoleCommand cmd, string query)
        {
            if (string.IsNullOrEmpty(query)) return 0;
            int best = ConsoleFuzzyMatcher.ScoreCommand(query, cmd.Name, cmd.Description);
            if (best < 0 && GetGroupDisplayName(ResolveGroupKey(cmd)).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) best = ConsoleFuzzyMatcher.TierDescription;
            if (best < 0 && cmd.Aliases != null)
                for (int a = 0; a < cmd.Aliases.Count; a++) { int s = ConsoleFuzzyMatcher.ScoreCommand(query, cmd.Aliases[a], null); if (s >= 0 && (best < 0 || s < best)) best = s; }
            return best;
        }

        public static bool IsVector3Type(Type t) => t != null && string.Equals((Nullable.GetUnderlyingType(t) ?? t).FullName, "UnityEngine.Vector3", StringComparison.Ordinal);
        public static bool IsBoolType(Type t) => t != null && (Nullable.GetUnderlyingType(t) ?? t) == typeof(bool);
        public static bool IsEnumType(Type t, out Type enumType) { enumType = t != null ? (Nullable.GetUnderlyingType(t) ?? t) : null; if (enumType == null || !enumType.IsEnum) { enumType = null; return false; } return true; }
        public static string FormatTypeName(Type valueType) => valueType == null ? string.Empty : ConsoleCommandDisplay.TypeName(valueType);

        public static string FormatDefaultValue(ConsoleParameter p) =>
            p == null || !p.IsOptional || p.DefaultValue == null ? string.Empty
            : p.DefaultValue is bool b ? (b ? "true" : "false")
            : p.DefaultValue is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : p.DefaultValue.ToString() ?? string.Empty;

        public static bool TryBuildCommandLine(ConsoleCommand command, IReadOnlyList<string> rawValues, out string commandLine, out string validationError)
        {
            commandLine = validationError = string.Empty;
            if (command == null) { validationError = "未选择命令。"; return false; }
            int count = command.Parameters.Count;
            if (count == 0) { commandLine = command.Name; return true; }

            var values = new string[count]; int emitCount = 0;
            for (int i = 0; i < count; i++)
            {
                var p = command.Parameters[i];
                string supplied = rawValues != null && i < rawValues.Count ? (rawValues[i] ?? string.Empty).Trim() : string.Empty;
                string def = FormatDefaultValue(p);
                if (string.IsNullOrEmpty(supplied)) { if (!p.IsOptional) { validationError = "请填写必填参数：" + p.Name; return false; } values[i] = def; }
                else values[i] = supplied;
                if (!p.IsOptional || (!string.IsNullOrEmpty(supplied) && !string.Equals(supplied, def, StringComparison.OrdinalIgnoreCase))) emitCount = i + 1;
            }
            var sb = new StringBuilder(command.Name.Length + emitCount * 16).Append(command.Name);
            for (int i = 0; i < emitCount; i++) sb.Append(' ').Append(FormatArgumentToken(values[i], command.Parameters[i].IsVariadic));
            commandLine = sb.ToString();
            return true;
        }

        public static string FormatArgumentToken(string value, bool isVariadic = false)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            if (isVariadic) return value;
            bool hasSpace = false, hasSpecial = false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (c == '"' || c == '\'' || c == '\\') return ConsoleLexer.Quote(value);
                if (char.IsWhiteSpace(c)) hasSpace = true;
                else if (c == '(' || c == ')' || c == '[' || c == ']' || c == '{' || c == '}') hasSpecial = true;
            }
            if (!hasSpace && !hasSpecial) return value;
            return ConsoleLexer.TryRead(value + " _s", out var t, out _) && t.Count == 2
                && string.Equals(t[0].Text, value, StringComparison.Ordinal) && string.Equals(t[1].Text, "_s", StringComparison.Ordinal)
                ? value : ConsoleLexer.Quote(value);
        }

        private static string ExtractDomainToken(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var parts = name.Trim().Split(new[] { '-', '.', '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return string.Empty;
            if (parts[0].Equals("ze", StringComparison.OrdinalIgnoreCase)) return "ze";
            return parts.Length >= 2 && (parts[0].Equals("dev", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("p5", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("pob", StringComparison.OrdinalIgnoreCase)) ? parts[1] : parts[0];
        }
    }
}
