using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ZeroEngine.Editor.Dashboard
{
    internal static partial class DashboardCatalogBuilder
    {
        private static void ValidateSurfaceGroups(IReadOnlyList<DashboardEntry> entries, List<DashboardDiagnostic> diagnostics)
        {
            foreach (var g in entries.Where(e => !e.Isolated && !e.HiddenByReplacement && e.ContentType == DashboardEntryContentType.Action && !string.IsNullOrEmpty(e.SurfaceId))
                         .GroupBy(e => e.DisplayModuleId + "/" + e.SurfaceId, StringComparer.Ordinal))
            {
                var members = g.ToArray();
                if (members.Length < 2) continue;
                var first = members[0];
                bool valid = members.All(e => e.Category == first.Category && e.Section == first.Section) &&
                             members.Select(e => e.SurfaceDisplayName).Where(v => !string.IsNullOrEmpty(v)).Distinct(StringComparer.Ordinal).Count() <= 1 &&
                             members.Count(e => e.SurfaceDefault) <= 1;
                if (valid) continue;
                foreach (var e in members)
                {
                    e.SurfaceGroupingRejected = true;
                    diagnostics.Add(EntryError("surface-contract-conflict", $"Surface '{g.Key}' has incompatible category, section, display name, or defaults; entries are shown separately.", e));
                }
            }
        }

        private static void ValidateMountTargets(IReadOnlyList<DashboardModule> modules, IReadOnlyList<DashboardEntry> entries, List<DashboardDiagnostic> diagnostics)
        {
            var active = new HashSet<string>(modules.Select(m => m.ModuleId), StringComparer.Ordinal);
            foreach (var e in entries.Where(e => !e.Isolated && !string.IsNullOrEmpty(e.MountModuleId) && !active.Contains(e.MountModuleId)))
            {
                e.Isolated = true;
                diagnostics.Add(new DashboardDiagnostic(DashboardDiagnosticSeverity.Warning, "mount-target-missing", $"Mount target module '{e.MountModuleId}' is missing or isolated; the entry is hidden.", e.SourcePath, e.ModuleId, e.Id, e.MenuPath));
            }
        }

        private static void IsolateEntryConflicts(IReadOnlyList<DashboardEntry> entries, List<DashboardDiagnostic> diagnostics)
        {
            foreach (var g in entries.GroupBy(e => e.FullId, StringComparer.Ordinal).Where(g => g.Count() > 1))
                foreach (var e in g) { e.Isolated = true; diagnostics.Add(EntryError("duplicate-entry-id", $"Duplicate full entry ID '{e.FullId}'; all conflicting entries are isolated.", e)); }

            foreach (var g in entries.Where(e => !e.Isolated && e.IsLegacy && !string.IsNullOrEmpty(e.MenuPath)).GroupBy(e => e.MenuPath, StringComparer.Ordinal).Where(g => g.Count() > 1))
                foreach (var e in g) { e.Isolated = true; diagnostics.Add(EntryError("duplicate-menu-path", $"Menu path '{e.MenuPath}' is declared by multiple entries; all are isolated.", e)); }
        }

        private static void IsolateActionBindingConflicts(IReadOnlyList<DashboardEntry> entries, List<DashboardDiagnostic> diagnostics)
        {
            foreach (var g in entries.Where(e => !e.Isolated && e.ExecutionKind == DashboardEntryExecutionKind.Provider).GroupBy(e => e.ProviderId + "/" + e.ActionId, StringComparer.Ordinal).Where(g => g.Count() > 1))
                foreach (var e in g) { e.Isolated = true; diagnostics.Add(EntryError("duplicate-action-binding", $"Provider action '{g.Key}' is bound by multiple entries; all are isolated.", e)); }
        }

        private static void ApplyReplacements(IReadOnlyList<DashboardModule> modules, IReadOnlyList<DashboardEntry> entries, HashSet<string> installedNames, List<DashboardDiagnostic> diagnostics)
        {
            var active = entries.Where(e => !e.Isolated).ToDictionary(e => e.FullId, StringComparer.Ordinal);
            var known = new HashSet<string>(modules.Select(m => m.ModuleId).Concat(installedNames), StringComparer.Ordinal);
            var edges = new List<(DashboardEntry From, DashboardEntry Target)>();

            foreach (var e in active.Values.OrderBy(i => i.FullId, StringComparer.Ordinal))
                foreach (string targetId in e.Replaces.OrderBy(i => i, StringComparer.Ordinal))
                {
                    if (!known.Contains(targetId.Substring(0, targetId.IndexOf('/')))) continue;
                    if (!active.TryGetValue(targetId, out var target))
                        diagnostics.Add(new DashboardDiagnostic(DashboardDiagnosticSeverity.Warning, "replacement-target-missing", $"Replacement target '{targetId}' is missing or isolated.", e.SourcePath, e.ModuleId, e.Id, e.MenuPath));
                    else edges.Add((e, target));
                }

            foreach (var g in edges.GroupBy(edge => edge.Target.FullId, StringComparer.Ordinal))
            {
                var replacers = g.Select(edge => edge.From).Distinct().ToArray();
                if (replacers.Length < 2) continue;
                foreach (var r in replacers) { r.Isolated = true; diagnostics.Add(EntryError("multiple-replacers", $"Multiple entries replace '{g.Key}'; all replacers are isolated.", r)); }
            }

            edges = edges.Where(edge => !edge.From.Isolated && !edge.Target.Isolated).ToList();
            foreach (var e in FindCycleNodes(edges).OrderBy(i => i.FullId, StringComparer.Ordinal))
            { e.Isolated = true; diagnostics.Add(EntryError("replacement-cycle", "Entry participates in a replacement cycle and is isolated.", e)); }

            foreach (var edge in edges.Where(edge => !edge.From.Isolated && !edge.Target.Isolated))
                edge.Target.HiddenByReplacement = true;
        }

        private static HashSet<DashboardEntry> FindCycleNodes(IReadOnlyList<(DashboardEntry From, DashboardEntry Target)> edges)
        {
            var outgoing = edges.GroupBy(e => e.From).ToDictionary(g => g.Key, g => g.Select(e => e.Target).ToArray());
            var state = new Dictionary<DashboardEntry, int>();
            var stack = new List<DashboardEntry>();
            var cycles = new HashSet<DashboardEntry>();
            foreach (var e in edges.SelectMany(edge => new[] { edge.From, edge.Target }).Distinct())
                Visit(e, outgoing, state, stack, cycles);
            return cycles;
        }

        private static void Visit(DashboardEntry entry, Dictionary<DashboardEntry, DashboardEntry[]> outgoing, Dictionary<DashboardEntry, int> state, List<DashboardEntry> stack, HashSet<DashboardEntry> cycles)
        {
            if (state.TryGetValue(entry, out int s))
            {
                if (s == 1) for (int i = Math.Max(stack.IndexOf(entry), 0); i < stack.Count; i++) cycles.Add(stack[i]);
                return;
            }
            state[entry] = 1; stack.Add(entry);
            if (outgoing.TryGetValue(entry, out var targets)) foreach (var t in targets) Visit(t, outgoing, state, stack, cycles);
            stack.RemoveAt(stack.Count - 1); state[entry] = 2;
        }

        private static string ValidateDocumentationPath(string value, string rootPath, List<string> errors)
        {
            value = Trim(value);
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (Path.IsPathRooted(value) || value.Split('/', '\\').Any(s => s == "..")) { errors.Add("documentationPath must stay below its descriptor root."); return string.Empty; }
            try
            {
                string root = Path.GetFullPath(rootPath);
                string candidate = Path.GetFullPath(Path.Combine(root, value));
                string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { errors.Add("documentationPath escapes its descriptor root."); return string.Empty; }
                return candidate;
            }
            catch { errors.Add("documentationPath is invalid."); return string.Empty; }
        }

        private static string ValidateDocumentationUrl(string value, List<string> errors)
        {
            value = Trim(value);
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            { errors.Add("documentationUrl must use https."); return string.Empty; }
            return uri.AbsoluteUri;
        }

        private static bool IsValidMenuPath(string v) =>
            !string.IsNullOrWhiteSpace(v) && v.IndexOf('/') > 0 && !v.StartsWith("/", StringComparison.Ordinal) &&
            !v.EndsWith("/", StringComparison.Ordinal) && !v.Contains("//") && !ShortcutSuffixPattern.IsMatch(v);

        private static bool TryParseKind(string v, out DashboardEntryKind r) =>
            (r = Trim(v) switch { "window" => DashboardEntryKind.Window, "command" => DashboardEntryKind.Command, _ => (DashboardEntryKind)(-1) }) >= 0;

        private static bool TryParseSafety(string v, out DashboardEntrySafety r) =>
            (r = Trim(v) switch { "navigation" => DashboardEntrySafety.Navigation, "read-only" => DashboardEntrySafety.ReadOnly, "project-write" => DashboardEntrySafety.ProjectWrite, "destructive" => DashboardEntrySafety.Destructive, _ => (DashboardEntrySafety)(-1) }) >= 0;

        private static bool TryParseAvailability(string v, out DashboardEntryAvailability r) =>
            (r = Trim(v) switch { "always" => DashboardEntryAvailability.Always, "edit-mode" => DashboardEntryAvailability.EditMode, "play-mode" => DashboardEntryAvailability.PlayMode, _ => (DashboardEntryAvailability)(-1) }) >= 0;

        private static bool TryParseScope(string v, out DashboardModuleScope r) =>
            (r = Trim(v) switch { "universal" => DashboardModuleScope.Universal, "project" => DashboardModuleScope.Project, _ => (DashboardModuleScope)(-1) }) >= 0;

        private static bool TryParseVisibility(string v, out DashboardEntryVisibility r) =>
            (r = Trim(v) switch { "primary" => DashboardEntryVisibility.Primary, "advanced" => DashboardEntryVisibility.Advanced, "maintenance" => DashboardEntryVisibility.Maintenance, _ => (DashboardEntryVisibility)(-1) }) >= 0;

        private static bool TryParseContentType(string v, out DashboardEntryContentType r) =>
            (r = Trim(v) switch { "" or "action" => DashboardEntryContentType.Action, "reference" => DashboardEntryContentType.Reference, _ => (DashboardEntryContentType)(-1) }) >= 0;

        private static bool ContainsMarkup(string v) => !string.IsNullOrEmpty(v) && (v.IndexOf('<') >= 0 || v.IndexOf('>') >= 0);
        private static string Trim(string v) => v == null ? string.Empty : v.Trim();
        private static DashboardDiagnostic Error(string code, string msg, string path, string modId = null) => new(DashboardDiagnosticSeverity.Error, code, msg, path, modId);
        private static DashboardDiagnostic EntryError(string code, string msg, DashboardEntry e) => new(DashboardDiagnosticSeverity.Error, code, msg, e.SourcePath, e.ModuleId, e.Id, e.MenuPath);
    }
}
