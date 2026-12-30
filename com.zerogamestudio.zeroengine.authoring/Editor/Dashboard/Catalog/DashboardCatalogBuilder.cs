using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZeroEngine.Editor.Dashboard
{
    internal static partial class DashboardCatalogBuilder
    {
        private static readonly Regex ModuleIdPattern = new("^[a-z0-9]+(?:[.-][a-z0-9]+)*$", RegexOptions.CultureInvariant);
        private static readonly Regex EntryIdPattern = new("^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant);
        private static readonly Regex FullEntryIdPattern = new("^[a-z0-9]+(?:[.-][a-z0-9]+)*/[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant);
        private static readonly Regex EntriesFieldPattern = new("\\\"entries\\\"\\s*:", RegexOptions.CultureInvariant);
        private static readonly Regex ShortcutSuffixPattern = new("\\s[%#&_][^\\s]*$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> LegacyCategories = new(StringComparer.Ordinal) { "authoring", "diagnostics", "setup", "documentation" };
        private static readonly HashSet<string> CategoriesV2 = new(StringComparer.Ordinal) { "authoring", "data-localization", "assets-build", "diagnostics", "test-release", "system-setup" };

        internal static DashboardCatalog Build(IReadOnlyList<DashboardDescriptorSource> sources, IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            sources ??= Array.Empty<DashboardDescriptorSource>();
            installedPackages ??= Array.Empty<DashboardInstalledPackage>();
            var diagnostics = new List<DashboardDiagnostic>();
            var installedNames = new HashSet<string>(installedPackages.Select(p => p.Name), StringComparer.Ordinal);
            var parsed = sources.OrderBy(s => s.SourcePath, StringComparer.Ordinal).Select(s => Parse(s, installedNames, diagnostics)).Where(m => m != null).ToList();

            var dupModIds = new HashSet<string>(parsed.GroupBy(m => m.ModuleId, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.Ordinal);
            foreach (var m in parsed.Where(m => dupModIds.Contains(m.ModuleId)))
                diagnostics.Add(Error("duplicate-module-id", $"Multiple descriptors declare moduleId '{m.ModuleId}'; all are isolated.", m.Source.SourcePath, m.ModuleId));

            var active = parsed.Where(m => !dupModIds.Contains(m.ModuleId)).ToList();
            var entries = active.SelectMany(m => m.Entries).ToList();
            IsolateEntryConflicts(entries, diagnostics);
            IsolateActionBindingConflicts(entries, diagnostics);
            ValidateMountTargets(active, entries, diagnostics);
            ApplyReplacements(active, entries, installedNames, diagnostics);
            ValidateSurfaceGroups(entries, diagnostics);

            var displayEntries = entries.Where(e => !e.Isolated).ToArray();
            var orderedModules = active
                .OrderBy(m => m.Order).ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.ModuleId, StringComparer.Ordinal)
                .Select(m => new DashboardModule(
                    m.ModuleId, m.DisplayName, m.Description, m.Order, m.DocumentationPath, m.DocumentationUrl, m.Source,
                    m.Entries.Where(e => !e.Isolated).OrderBy(e => e.Order).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FullId, StringComparer.Ordinal).ToArray(),
                    displayEntries.Where(e => e.DisplayModuleId == m.ModuleId).OrderBy(e => e.Order).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FullId, StringComparer.Ordinal).ToArray(),
                    m.Panels.OrderBy(p => p.Order).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.FullId, StringComparer.Ordinal).ToArray(),
                    m.SchemaVersion, m.Scope, m.ProjectId, m.ProjectDisplayName)).ToArray();

            return new DashboardCatalog(
                orderedModules,
                installedPackages.OrderBy(p => p.Name, StringComparer.Ordinal).ToArray(),
                diagnostics.OrderByDescending(i => i.Severity).ThenBy(i => i.SourcePath, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.EntryId, StringComparer.Ordinal).ToArray());
        }

        private static DashboardModule Parse(DashboardDescriptorSource source, HashSet<string> installedNames, List<DashboardDiagnostic> diagnostics)
        {
            if (!string.IsNullOrEmpty(source.ReadError)) { diagnostics.Add(Error("descriptor-read-failed", source.ReadError, source.SourcePath)); return null; }
            if (string.IsNullOrWhiteSpace(source.Json)) { diagnostics.Add(Error("descriptor-empty", "Descriptor is empty.", source.SourcePath)); return null; }
            DashboardDescriptorData data;
            try { data = JsonUtility.FromJson<DashboardDescriptorData>(source.Json); }
            catch (Exception ex) { diagnostics.Add(Error("descriptor-json-invalid", ex.Message, source.SourcePath)); return null; }
            if (data == null) { diagnostics.Add(Error("descriptor-json-invalid", "Descriptor JSON did not produce an object.", source.SourcePath)); return null; }

            var errors = new List<string>();
            string moduleId = Trim(data.moduleId), displayName = Trim(data.displayName);
            bool isV2 = data.schemaVersion == 2;

            if (data.schemaVersion != 1 && !isV2) errors.Add("schemaVersion must be 1 or 2.");
            if (!ModuleIdPattern.IsMatch(moduleId)) errors.Add("moduleId must be a lowercase ASCII stable ID.");
            if (string.IsNullOrEmpty(displayName)) errors.Add("displayName is required.");
            if (ContainsMarkup(data.description)) errors.Add("description must not contain markup.");
            if (!EntriesFieldPattern.IsMatch(source.Json) || data.entries == null) errors.Add("entries must be present as an array.");
            if (source.Kind == DashboardSourceKind.Package && moduleId != source.PackageName) errors.Add("Package descriptor moduleId must equal PackageInfo.name.");
            if (source.Kind == DashboardSourceKind.Project && installedNames.Contains(moduleId)) errors.Add("Project descriptor moduleId must not impersonate an installed package.");

            DashboardModuleScope scope = DashboardModuleScope.Universal;
            string projectId = string.Empty, projectDisplayName = string.Empty;
            if (isV2)
            {
                if (!TryParseScope(data.scope, out scope)) errors.Add("scope must be universal or project.");
                projectId = Trim(data.projectId); projectDisplayName = Trim(data.projectDisplayName);
                if (scope == DashboardModuleScope.Project)
                {
                    if (!ModuleIdPattern.IsMatch(projectId)) errors.Add("projectId must be a lowercase ASCII stable ID for project scope.");
                    if (string.IsNullOrEmpty(projectDisplayName) || ContainsMarkup(projectDisplayName)) errors.Add("projectDisplayName is required and must not contain markup for project scope.");
                }
                else if (!string.IsNullOrEmpty(projectId) || !string.IsNullOrEmpty(projectDisplayName))
                    errors.Add("universal scope must not declare projectId or projectDisplayName.");
            }

            string docRoot = isV2 && source.Kind == DashboardSourceKind.Project ? source.ProjectRootPath : source.RootPath;
            string docPath = ValidateDocumentationPath(data.documentationPath, docRoot, errors);
            string docUrl = ValidateDocumentationUrl(data.documentationUrl, errors);
            var entries = new List<DashboardEntry>();
            var entryIds = new HashSet<string>(StringComparer.Ordinal);
            if (data.entries != null)
                for (int i = 0; i < data.entries.Length; i++)
                {
                    var e = ParseEntry(data.entries[i], moduleId, source.SourcePath, docRoot, data.schemaVersion, i, errors);
                    if (e != null) { if (!entryIds.Add(e.Id)) errors.Add($"entries contains duplicate id '{e.Id}'."); entries.Add(e); }
                }

            var panels = new List<DashboardPanel>();
            var panelIds = new HashSet<string>(StringComparer.Ordinal);
            if (data.panels != null)
                for (int i = 0; i < data.panels.Length; i++)
                {
                    var p = ParsePanel(data.panels[i], moduleId, source.SourcePath, i, errors);
                    if (p != null) { if (!panelIds.Add(p.Id)) errors.Add($"panels contains duplicate id '{p.Id}'."); panels.Add(p); }
                }

            if (errors.Count > 0) { diagnostics.Add(Error("descriptor-invalid", string.Join(" ", errors.Distinct()), source.SourcePath, moduleId)); return null; }
            if (!isV2) diagnostics.Add(new DashboardDiagnostic(DashboardDiagnosticSeverity.Warning, "legacy-schema-v1", "Schema v1 entry execution is deprecated and supported only through Dashboard 4.x.", source.SourcePath, moduleId));
            return new DashboardModule(moduleId, displayName, data.description ?? string.Empty, data.order, docPath, docUrl, source, entries, panels: panels, schemaVersion: data.schemaVersion, scope: scope, projectId: projectId, projectDisplayName: projectDisplayName);
        }

        private static DashboardEntry ParseEntry(DashboardEntryData d, string moduleId, string sourcePath, string docRoot, int schemaVersion, int index, List<string> errors)
        {
            string px = $"entries[{index}] ";
            if (d == null) { errors.Add($"entries[{index}] must be an object."); return null; }
            string id = Trim(d.id), displayName = Trim(d.displayName), category = Trim(d.category), menuPath = Trim(d.menuPath);
            string confirmation = Trim(d.confirmation), mountMod = Trim(d.mountModuleId), section = Trim(d.section);
            string surfaceId = Trim(d.surfaceId), surfaceName = Trim(d.surfaceDisplayName), surfaceAct = Trim(d.surfaceActionLabel);
            string usage = Trim(d.usage), providerId = Trim(d.providerId), actionId = Trim(d.actionId);
            bool isV2 = schemaVersion == 2;

            if (!EntryIdPattern.IsMatch(id)) errors.Add(px + "id must be lowercase kebab-case.");
            if (string.IsNullOrEmpty(displayName)) errors.Add(px + "displayName is required.");
            if (ContainsMarkup(d.description)) errors.Add(px + "description must not contain markup.");
            if (ContainsMarkup(usage)) errors.Add(px + "usage must not contain markup.");
            if (!string.IsNullOrEmpty(mountMod) && !ModuleIdPattern.IsMatch(mountMod)) errors.Add(px + "mountModuleId must be a lowercase ASCII stable ID.");
            if (!string.IsNullOrEmpty(surfaceId) && !EntryIdPattern.IsMatch(surfaceId)) errors.Add(px + "surfaceId must be lowercase kebab-case.");
            if (ContainsMarkup(section)) errors.Add(px + "section must not contain markup.");
            if (ContainsMarkup(surfaceName)) errors.Add(px + "surfaceDisplayName must not contain markup.");
            if (ContainsMarkup(surfaceAct)) errors.Add(px + "surfaceActionLabel must not contain markup.");
            if (!(isV2 ? CategoriesV2 : LegacyCategories).Contains(category)) errors.Add(px + "category is invalid.");
            if (!TryParseKind(d.kind, out var kind)) errors.Add(px + "kind is invalid.");
            if (!TryParseSafety(d.safety, out var safety)) errors.Add(px + "safety is invalid.");
            if (!TryParseAvailability(d.availability, out var availability)) errors.Add(px + "availability is invalid.");
            if (kind == DashboardEntryKind.Window && safety != DashboardEntrySafety.Navigation) errors.Add(px + "window entries must use navigation safety.");
            if ((safety == DashboardEntrySafety.ProjectWrite || safety == DashboardEntrySafety.Destructive) && string.IsNullOrEmpty(confirmation))
                errors.Add(px + "confirmation is required for write-capable entries.");

            var execKind = DashboardEntryExecutionKind.LegacyMenu;
            var visibility = DashboardEntryVisibility.Primary;
            var contentType = DashboardEntryContentType.Action;
            if (isV2)
            {
                if (!string.IsNullOrEmpty(menuPath)) errors.Add(px + "menuPath is not allowed in schema v2.");
                if (Trim(d.executionKind) != "provider") errors.Add(px + "executionKind must be provider in schema v2.");
                else execKind = DashboardEntryExecutionKind.Provider;
                if (!ModuleIdPattern.IsMatch(providerId)) errors.Add(px + "providerId must be a lowercase ASCII stable ID.");
                if (!EntryIdPattern.IsMatch(actionId)) errors.Add(px + "actionId must be lowercase kebab-case.");
                if (!TryParseVisibility(d.visibility, out visibility)) errors.Add(px + "visibility is invalid.");
                if (!TryParseContentType(d.contentType, out contentType)) errors.Add(px + "contentType must be action or reference.");
                if (safety == DashboardEntrySafety.Destructive && visibility != DashboardEntryVisibility.Maintenance) errors.Add(px + "destructive entries must use maintenance visibility.");
                if (safety == DashboardEntrySafety.ProjectWrite && visibility == DashboardEntryVisibility.Primary) errors.Add(px + "project-write entries must use advanced or maintenance visibility.");
                if (contentType == DashboardEntryContentType.Reference && safety != DashboardEntrySafety.Navigation && safety != DashboardEntrySafety.ReadOnly)
                    errors.Add(px + "reference entries must use navigation or read-only safety.");
            }
            else if (!IsValidMenuPath(menuPath)) errors.Add(px + "menuPath must be a full path without a shortcut suffix.");

            var keywords = new List<string>();
            if (d.legacyKeywords != null)
                foreach (string raw in d.legacyKeywords)
                {
                    string kw = Trim(raw);
                    if (string.IsNullOrEmpty(kw) || ContainsMarkup(kw)) errors.Add(px + "legacyKeywords must contain non-empty text without markup.");
                    else if (!keywords.Contains(kw, StringComparer.OrdinalIgnoreCase)) keywords.Add(kw);
                }

            var docErrs = new List<string>();
            string docPath = isV2 ? ValidateDocumentationPath(d.documentationPath, docRoot, docErrs) : string.Empty;
            string docUrl = isV2 ? ValidateDocumentationUrl(d.documentationUrl, docErrs) : string.Empty;
            foreach (string err in docErrs) errors.Add(px + err);

            var replaces = new List<string>();
            if (d.replaces != null)
                foreach (string raw in d.replaces)
                {
                    string r = Trim(raw);
                    if (!FullEntryIdPattern.IsMatch(r)) errors.Add(px + $"replaces contains invalid full entry ID '{r}'.");
                    else if (!replaces.Contains(r, StringComparer.Ordinal)) replaces.Add(r);
                }

            return new DashboardEntry(moduleId, id, displayName, d.description, category, kind, menuPath, d.order, safety, confirmation, availability, replaces, mountMod, sourcePath, section, surfaceId, surfaceName, surfaceAct, d.surfaceDefault, usage, execKind, providerId, actionId, visibility, keywords, docPath, docUrl, contentType);
        }

        private static DashboardPanel ParsePanel(DashboardPanelData d, string moduleId, string sourcePath, int index, List<string> errors)
        {
            string px = $"panels[{index}] ";
            if (d == null) { errors.Add($"panels[{index}] must be an object."); return null; }
            string id = Trim(d.id), displayName = Trim(d.displayName), desc = Trim(d.description), usage = Trim(d.usage), section = Trim(d.section), providerId = Trim(d.providerId);
            var caps = new List<string>();
            if (d.zeroEngineCapabilityPackages != null)
                foreach (string raw in d.zeroEngineCapabilityPackages)
                {
                    string p = Trim(raw);
                    if (!ModuleIdPattern.IsMatch(p) || !p.StartsWith("com.zerogamestudio.zeroengine.", StringComparison.Ordinal))
                        errors.Add(px + "zeroEngineCapabilityPackages must contain ZeroEngine package IDs.");
                    else if (!caps.Contains(p, StringComparer.Ordinal)) caps.Add(p);
                }

            if (!EntryIdPattern.IsMatch(id)) errors.Add(px + "id must be lowercase kebab-case.");
            if (string.IsNullOrEmpty(displayName)) errors.Add(px + "displayName is required.");
            if (ContainsMarkup(displayName) || ContainsMarkup(desc) || ContainsMarkup(usage) || ContainsMarkup(section)) errors.Add(px + "display text must not contain markup.");
            if (!ModuleIdPattern.IsMatch(providerId)) errors.Add(px + "providerId must be a lowercase ASCII stable ID.");
            if (!TryParseSafety(d.safety, out var safety)) errors.Add(px + "safety is invalid.");
            if (!TryParseAvailability(d.availability, out var availability)) errors.Add(px + "availability is invalid.");
            return new DashboardPanel(moduleId, id, displayName, desc, usage, section, providerId, d.order, safety, availability, sourcePath, caps);
        }
    }
}
