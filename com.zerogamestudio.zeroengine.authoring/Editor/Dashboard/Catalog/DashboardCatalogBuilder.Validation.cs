using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZeroEngine.Editor.Dashboard
{
    internal static partial class DashboardCatalogBuilder
    {
        private static void ValidateSurfaceGroups(
            IReadOnlyList<DashboardEntry> entries,
            List<DashboardDiagnostic> diagnostics)
        {
            foreach (IGrouping<string, DashboardEntry> group in entries
                         .Where(entry => !entry.Isolated &&
                                         !entry.HiddenByReplacement &&
                                         entry.ContentType == DashboardEntryContentType.Action &&
                                         !string.IsNullOrEmpty(entry.SurfaceId))
                         .GroupBy(entry => entry.DisplayModuleId + "/" + entry.SurfaceId, StringComparer.Ordinal))
            {
                DashboardEntry[] members = group.ToArray();
                if (members.Length < 2)
                    continue;

                DashboardEntry first = members[0];
                string[] names = members.Select(entry => entry.SurfaceDisplayName)
                    .Where(value => !string.IsNullOrEmpty(value))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                bool valid = members.All(entry => string.Equals(entry.Category, first.Category, StringComparison.Ordinal)) &&
                             members.All(entry => string.Equals(entry.Section, first.Section, StringComparison.Ordinal)) &&
                             names.Length <= 1 &&
                             members.Count(entry => entry.SurfaceDefault) <= 1;
                if (valid)
                    continue;

                foreach (DashboardEntry entry in members)
                {
                    entry.SurfaceGroupingRejected = true;
                    diagnostics.Add(EntryError(
                        "surface-contract-conflict",
                        "Surface '" + group.Key + "' has incompatible category, section, display name, or defaults; entries are shown separately.",
                        entry));
                }
            }
        }

        private static void ValidateMountTargets(
            IReadOnlyList<DashboardModule> modules,
            IReadOnlyList<DashboardEntry> entries,
            List<DashboardDiagnostic> diagnostics)
        {
            var activeModuleIds = new HashSet<string>(
                modules.Select(module => module.ModuleId),
                StringComparer.Ordinal);

            foreach (DashboardEntry entry in entries.Where(entry =>
                         !entry.Isolated &&
                         !string.IsNullOrEmpty(entry.MountModuleId) &&
                         !activeModuleIds.Contains(entry.MountModuleId)))
            {
                entry.Isolated = true;
                diagnostics.Add(new DashboardDiagnostic(
                    DashboardDiagnosticSeverity.Warning,
                    "mount-target-missing",
                    "Mount target module '" + entry.MountModuleId + "' is missing or isolated; the entry is hidden.",
                    entry.SourcePath,
                    entry.ModuleId,
                    entry.Id,
                    entry.MenuPath));
            }
        }

        private static void IsolateEntryConflicts(
            IReadOnlyList<DashboardEntry> entries,
            List<DashboardDiagnostic> diagnostics)
        {
            foreach (IGrouping<string, DashboardEntry> group in entries.GroupBy(entry => entry.FullId, StringComparer.Ordinal))
            {
                if (group.Count() < 2)
                    continue;
                foreach (DashboardEntry entry in group)
                {
                    entry.Isolated = true;
                    diagnostics.Add(EntryError(
                        "duplicate-entry-id",
                        "Duplicate full entry ID '" + entry.FullId + "'; all conflicting entries are isolated.",
                        entry));
                }
            }

            foreach (IGrouping<string, DashboardEntry> group in entries
                         .Where(entry => !entry.Isolated && entry.IsLegacy && !string.IsNullOrEmpty(entry.MenuPath))
                         .GroupBy(entry => entry.MenuPath, StringComparer.Ordinal))
            {
                if (group.Count() < 2)
                    continue;
                foreach (DashboardEntry entry in group)
                {
                    entry.Isolated = true;
                    diagnostics.Add(EntryError(
                        "duplicate-menu-path",
                        "Menu path '" + entry.MenuPath + "' is declared by multiple entries; all are isolated.",
                        entry));
                }
            }
        }

        private static void IsolateActionBindingConflicts(
            IReadOnlyList<DashboardEntry> entries,
            List<DashboardDiagnostic> diagnostics)
        {
            foreach (IGrouping<string, DashboardEntry> group in entries
                         .Where(entry => !entry.Isolated && entry.ExecutionKind == DashboardEntryExecutionKind.Provider)
                         .GroupBy(entry => entry.ProviderId + "/" + entry.ActionId, StringComparer.Ordinal))
            {
                if (group.Count() < 2)
                    continue;
                foreach (DashboardEntry entry in group)
                {
                    entry.Isolated = true;
                    diagnostics.Add(EntryError(
                        "duplicate-action-binding",
                        "Provider action '" + group.Key + "' is bound by multiple entries; all are isolated.",
                        entry));
                }
            }
        }

        private static void ApplyReplacements(
            IReadOnlyList<DashboardModule> modules,
            IReadOnlyList<DashboardEntry> entries,
            HashSet<string> installedPackageNames,
            List<DashboardDiagnostic> diagnostics)
        {
            var activeEntries = entries
                .Where(entry => !entry.Isolated)
                .ToDictionary(entry => entry.FullId, entry => entry, StringComparer.Ordinal);
            var knownModules = new HashSet<string>(modules.Select(module => module.ModuleId), StringComparer.Ordinal);
            knownModules.UnionWith(installedPackageNames);
            var edges = new List<ReplacementEdge>();

            foreach (DashboardEntry entry in activeEntries.Values.OrderBy(item => item.FullId, StringComparer.Ordinal))
            {
                foreach (string targetId in entry.Replaces.OrderBy(item => item, StringComparer.Ordinal))
                {
                    string targetModuleId = targetId.Substring(0, targetId.IndexOf('/', StringComparison.Ordinal));
                    if (!knownModules.Contains(targetModuleId))
                        continue;

                    if (!activeEntries.TryGetValue(targetId, out DashboardEntry target))
                    {
                        diagnostics.Add(new DashboardDiagnostic(
                            DashboardDiagnosticSeverity.Warning,
                            "replacement-target-missing",
                            "Replacement target '" + targetId + "' is missing or isolated.",
                            entry.SourcePath,
                            entry.ModuleId,
                            entry.Id,
                            entry.MenuPath));
                        continue;
                    }

                    edges.Add(new ReplacementEdge(entry, target));
                }
            }

            foreach (IGrouping<string, ReplacementEdge> group in edges.GroupBy(edge => edge.Target.FullId, StringComparer.Ordinal))
            {
                DashboardEntry[] replacers = group.Select(edge => edge.From).Distinct().ToArray();
                if (replacers.Length < 2)
                    continue;
                foreach (DashboardEntry replacer in replacers)
                {
                    replacer.Isolated = true;
                    diagnostics.Add(EntryError(
                        "multiple-replacers",
                        "Multiple entries replace '" + group.Key + "'; all replacers are isolated.",
                        replacer));
                }
            }

            edges = edges.Where(edge => !edge.From.Isolated && !edge.Target.Isolated).ToList();
            HashSet<DashboardEntry> cycleNodes = FindCycleNodes(edges);
            foreach (DashboardEntry entry in cycleNodes.OrderBy(item => item.FullId, StringComparer.Ordinal))
            {
                entry.Isolated = true;
                diagnostics.Add(EntryError(
                    "replacement-cycle",
                    "Entry participates in a replacement cycle and is isolated.",
                    entry));
            }

            foreach (ReplacementEdge edge in edges.Where(edge => !edge.From.Isolated && !edge.Target.Isolated))
                edge.Target.HiddenByReplacement = true;
        }

        private static HashSet<DashboardEntry> FindCycleNodes(IReadOnlyList<ReplacementEdge> edges)
        {
            var outgoing = edges
                .GroupBy(edge => edge.From)
                .ToDictionary(group => group.Key, group => group.Select(edge => edge.Target).ToArray());
            var state = new Dictionary<DashboardEntry, int>();
            var stack = new List<DashboardEntry>();
            var cycleNodes = new HashSet<DashboardEntry>();

            foreach (DashboardEntry entry in edges.SelectMany(edge => new[] { edge.From, edge.Target }).Distinct())
                Visit(entry, outgoing, state, stack, cycleNodes);
            return cycleNodes;
        }

        private static void Visit(
            DashboardEntry entry,
            IReadOnlyDictionary<DashboardEntry, DashboardEntry[]> outgoing,
            IDictionary<DashboardEntry, int> state,
            IList<DashboardEntry> stack,
            ISet<DashboardEntry> cycleNodes)
        {
            if (state.TryGetValue(entry, out int currentState))
            {
                if (currentState != 1)
                    return;
                int index = stack.IndexOf(entry);
                for (int i = Math.Max(index, 0); i < stack.Count; i++)
                    cycleNodes.Add(stack[i]);
                return;
            }

            state[entry] = 1;
            stack.Add(entry);
            if (outgoing.TryGetValue(entry, out DashboardEntry[] targets))
            {
                foreach (DashboardEntry target in targets)
                    Visit(target, outgoing, state, stack, cycleNodes);
            }
            stack.RemoveAt(stack.Count - 1);
            state[entry] = 2;
        }

        private static string ValidateDocumentationPath(string value, string rootPath, List<string> errors)
        {
            value = Trim(value);
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            if (Path.IsPathRooted(value) || value.Split('/', '\\').Any(segment => segment == ".."))
            {
                errors.Add("documentationPath must stay below its descriptor root.");
                return string.Empty;
            }

            try
            {
                string root = Path.GetFullPath(rootPath);
                string candidate = Path.GetFullPath(Path.Combine(root, value));
                string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add("documentationPath escapes its descriptor root.");
                    return string.Empty;
                }
                return candidate;
            }
            catch (Exception)
            {
                errors.Add("documentationPath is invalid.");
                return string.Empty;
            }
        }

        private static string ValidateDocumentationUrl(string value, List<string> errors)
        {
            value = Trim(value);
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("documentationUrl must use https.");
                return string.Empty;
            }
            return uri.AbsoluteUri;
        }

        private static bool IsValidMenuPath(string value)
        {
            return !string.IsNullOrWhiteSpace(value) &&
                   value.IndexOf('/') > 0 &&
                   !value.StartsWith("/", StringComparison.Ordinal) &&
                   !value.EndsWith("/", StringComparison.Ordinal) &&
                   !value.Contains("//") &&
                   !ShortcutSuffixPattern.IsMatch(value);
        }

        private static bool TryParseKind(string value, out DashboardEntryKind result)
        {
            switch (Trim(value))
            {
                case "window": result = DashboardEntryKind.Window; return true;
                case "command": result = DashboardEntryKind.Command; return true;
                default: result = default; return false;
            }
        }

        private static bool TryParseSafety(string value, out DashboardEntrySafety result)
        {
            switch (Trim(value))
            {
                case "navigation": result = DashboardEntrySafety.Navigation; return true;
                case "read-only": result = DashboardEntrySafety.ReadOnly; return true;
                case "project-write": result = DashboardEntrySafety.ProjectWrite; return true;
                case "destructive": result = DashboardEntrySafety.Destructive; return true;
                default: result = default; return false;
            }
        }

        private static bool TryParseAvailability(string value, out DashboardEntryAvailability result)
        {
            switch (Trim(value))
            {
                case "always": result = DashboardEntryAvailability.Always; return true;
                case "edit-mode": result = DashboardEntryAvailability.EditMode; return true;
                case "play-mode": result = DashboardEntryAvailability.PlayMode; return true;
                default: result = default; return false;
            }
        }

        private static bool TryParseScope(string value, out DashboardModuleScope result)
        {
            switch (Trim(value))
            {
                case "universal": result = DashboardModuleScope.Universal; return true;
                case "project": result = DashboardModuleScope.Project; return true;
                default: result = default; return false;
            }
        }

        private static bool TryParseVisibility(string value, out DashboardEntryVisibility result)
        {
            switch (Trim(value))
            {
                case "primary": result = DashboardEntryVisibility.Primary; return true;
                case "advanced": result = DashboardEntryVisibility.Advanced; return true;
                case "maintenance": result = DashboardEntryVisibility.Maintenance; return true;
                default: result = default; return false;
            }
        }

        private static bool TryParseContentType(string value, out DashboardEntryContentType result)
        {
            switch (Trim(value))
            {
                case "":
                case "action": result = DashboardEntryContentType.Action; return true;
                case "reference": result = DashboardEntryContentType.Reference; return true;
                default: result = default; return false;
            }
        }

        private static bool ContainsMarkup(string value)
        {
            return !string.IsNullOrEmpty(value) && (value.IndexOf('<') >= 0 || value.IndexOf('>') >= 0);
        }

        private static string Trim(string value)
        {
            return value == null ? string.Empty : value.Trim();
        }

        private static DashboardDiagnostic Error(
            string code,
            string message,
            string sourcePath,
            string moduleId = null)
        {
            return new DashboardDiagnostic(
                DashboardDiagnosticSeverity.Error,
                code,
                message,
                sourcePath,
                moduleId);
        }

        private static DashboardDiagnostic EntryError(string code, string message, DashboardEntry entry)
        {
            return new DashboardDiagnostic(
                DashboardDiagnosticSeverity.Error,
                code,
                message,
                entry.SourcePath,
                entry.ModuleId,
                entry.Id,
                entry.MenuPath);
        }

        private sealed class ReplacementEdge
        {
            internal ReplacementEdge(DashboardEntry from, DashboardEntry target)
            {
                From = from;
                Target = target;
            }

            internal DashboardEntry From { get; }
            internal DashboardEntry Target { get; }
        }
    }
}
