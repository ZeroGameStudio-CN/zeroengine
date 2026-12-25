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
        private static readonly Regex ModuleIdPattern = new Regex(
            "^[a-z0-9]+(?:[.-][a-z0-9]+)*$",
            RegexOptions.CultureInvariant);

        private static readonly Regex EntryIdPattern = new Regex(
            "^[a-z0-9]+(?:-[a-z0-9]+)*$",
            RegexOptions.CultureInvariant);

        private static readonly Regex FullEntryIdPattern = new Regex(
            "^[a-z0-9]+(?:[.-][a-z0-9]+)*/[a-z0-9]+(?:-[a-z0-9]+)*$",
            RegexOptions.CultureInvariant);

        private static readonly Regex EntriesFieldPattern = new Regex(
            "\\\"entries\\\"\\s*:",
            RegexOptions.CultureInvariant);

        private static readonly Regex ShortcutSuffixPattern = new Regex(
            "\\s[%#&_][^\\s]*$",
            RegexOptions.CultureInvariant);

        private static readonly HashSet<string> LegacyCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "authoring",
            "diagnostics",
            "setup",
            "documentation"
        };

        private static readonly HashSet<string> CategoriesV2 = new HashSet<string>(StringComparer.Ordinal)
        {
            "authoring",
            "data-localization",
            "assets-build",
            "diagnostics",
            "test-release",
            "system-setup"
        };

        internal static DashboardCatalog Build(
            IReadOnlyList<DashboardDescriptorSource> sources,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            sources = sources ?? Array.Empty<DashboardDescriptorSource>();
            installedPackages = installedPackages ?? Array.Empty<DashboardInstalledPackage>();

            var diagnostics = new List<DashboardDiagnostic>();
            var installedNames = new HashSet<string>(
                installedPackages.Select(package => package.Name),
                StringComparer.Ordinal);
            var parsedModules = new List<DashboardModule>();

            foreach (DashboardDescriptorSource source in sources.OrderBy(item => item.SourcePath, StringComparer.Ordinal))
            {
                DashboardModule module = Parse(source, installedNames, diagnostics);
                if (module != null)
                    parsedModules.Add(module);
            }

            var duplicateModuleIds = new HashSet<string>(
                parsedModules.GroupBy(module => module.ModuleId, StringComparer.Ordinal)
                    .Where(group => group.Count() > 1)
                    .Select(group => group.Key),
                StringComparer.Ordinal);

            foreach (DashboardModule module in parsedModules.Where(module => duplicateModuleIds.Contains(module.ModuleId)))
            {
                diagnostics.Add(Error(
                    "duplicate-module-id",
                    "Multiple descriptors declare moduleId '" + module.ModuleId + "'; all are isolated.",
                    module.Source.SourcePath,
                    module.ModuleId));
            }

            List<DashboardModule> activeModules = parsedModules
                .Where(module => !duplicateModuleIds.Contains(module.ModuleId))
                .ToList();
            List<DashboardEntry> entries = activeModules.SelectMany(module => module.Entries).ToList();

            IsolateEntryConflicts(entries, diagnostics);
            IsolateActionBindingConflicts(entries, diagnostics);
            ValidateMountTargets(activeModules, entries, diagnostics);
            ApplyReplacements(activeModules, entries, installedNames, diagnostics);
            ValidateSurfaceGroups(entries, diagnostics);

            DashboardEntry[] displayEntries = entries.Where(entry => !entry.Isolated).ToArray();

            DashboardModule[] orderedModules = activeModules
                .OrderBy(module => module.Order)
                .ThenBy(module => module.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(module => module.ModuleId, StringComparer.Ordinal)
                .Select(module => new DashboardModule(
                    module.ModuleId,
                    module.DisplayName,
                    module.Description,
                    module.Order,
                    module.DocumentationPath,
                    module.DocumentationUrl,
                    module.Source,
                    module.Entries
                        .Where(entry => !entry.Isolated)
                        .OrderBy(entry => entry.Order)
                        .ThenBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(entry => entry.FullId, StringComparer.Ordinal)
                        .ToArray(),
                    displayEntries
                        .Where(entry => string.Equals(entry.DisplayModuleId, module.ModuleId, StringComparison.Ordinal))
                        .OrderBy(entry => entry.Order)
                        .ThenBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(entry => entry.FullId, StringComparer.Ordinal)
                        .ToArray(),
                    module.Panels
                        .OrderBy(panel => panel.Order)
                        .ThenBy(panel => panel.DisplayName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(panel => panel.FullId, StringComparer.Ordinal)
                        .ToArray(),
                    module.SchemaVersion,
                    module.Scope,
                    module.ProjectId,
                    module.ProjectDisplayName))
                .ToArray();

            DashboardInstalledPackage[] orderedPackages = installedPackages
                .OrderBy(package => package.Name, StringComparer.Ordinal)
                .ToArray();
            DashboardDiagnostic[] orderedDiagnostics = diagnostics
                .OrderByDescending(item => item.Severity)
                .ThenBy(item => item.SourcePath, StringComparer.Ordinal)
                .ThenBy(item => item.Code, StringComparer.Ordinal)
                .ThenBy(item => item.EntryId, StringComparer.Ordinal)
                .ToArray();

            return new DashboardCatalog(orderedModules, orderedPackages, orderedDiagnostics);
        }

        private static DashboardModule Parse(
            DashboardDescriptorSource source,
            HashSet<string> installedPackageNames,
            List<DashboardDiagnostic> diagnostics)
        {
            var errors = new List<string>();
            if (!string.IsNullOrEmpty(source.ReadError))
            {
                diagnostics.Add(Error("descriptor-read-failed", source.ReadError, source.SourcePath));
                return null;
            }

            if (string.IsNullOrWhiteSpace(source.Json))
            {
                diagnostics.Add(Error("descriptor-empty", "Descriptor is empty.", source.SourcePath));
                return null;
            }

            DashboardDescriptorData data;
            try
            {
                data = JsonUtility.FromJson<DashboardDescriptorData>(source.Json);
            }
            catch (Exception exception)
            {
                diagnostics.Add(Error("descriptor-json-invalid", exception.Message, source.SourcePath));
                return null;
            }

            if (data == null)
            {
                diagnostics.Add(Error("descriptor-json-invalid", "Descriptor JSON did not produce an object.", source.SourcePath));
                return null;
            }

            string moduleId = Trim(data.moduleId);
            string displayName = Trim(data.displayName);
            bool isV2 = data.schemaVersion == 2;

            if (data.schemaVersion != 1 && !isV2)
                errors.Add("schemaVersion must be 1 or 2.");
            if (!ModuleIdPattern.IsMatch(moduleId))
                errors.Add("moduleId must be a lowercase ASCII stable ID.");
            if (string.IsNullOrEmpty(displayName))
                errors.Add("displayName is required.");
            if (ContainsMarkup(data.description))
                errors.Add("description must not contain markup.");
            if (!EntriesFieldPattern.IsMatch(source.Json) || data.entries == null)
                errors.Add("entries must be present as an array.");

            if (source.Kind == DashboardSourceKind.Package &&
                !string.Equals(moduleId, source.PackageName, StringComparison.Ordinal))
            {
                errors.Add("Package descriptor moduleId must equal PackageInfo.name.");
            }

            if (source.Kind == DashboardSourceKind.Project && installedPackageNames.Contains(moduleId))
                errors.Add("Project descriptor moduleId must not impersonate an installed package.");

            DashboardModuleScope scope = DashboardModuleScope.Universal;
            string projectId = string.Empty;
            string projectDisplayName = string.Empty;
            if (isV2)
            {
                if (!TryParseScope(data.scope, out scope))
                    errors.Add("scope must be universal or project.");
                projectId = Trim(data.projectId);
                projectDisplayName = Trim(data.projectDisplayName);
                if (scope == DashboardModuleScope.Project)
                {
                    if (!ModuleIdPattern.IsMatch(projectId))
                        errors.Add("projectId must be a lowercase ASCII stable ID for project scope.");
                    if (string.IsNullOrEmpty(projectDisplayName) || ContainsMarkup(projectDisplayName))
                        errors.Add("projectDisplayName is required and must not contain markup for project scope.");
                }
                else if (!string.IsNullOrEmpty(projectId) || !string.IsNullOrEmpty(projectDisplayName))
                {
                    errors.Add("universal scope must not declare projectId or projectDisplayName.");
                }
            }

            string documentationRoot = isV2 && source.Kind == DashboardSourceKind.Project
                ? source.ProjectRootPath
                : source.RootPath;
            string documentationPath = ValidateDocumentationPath(data.documentationPath, documentationRoot, errors);
            string documentationUrl = ValidateDocumentationUrl(data.documentationUrl, errors);
            var entries = new List<DashboardEntry>();
            var entryIds = new HashSet<string>(StringComparer.Ordinal);
            var panels = new List<DashboardPanel>();
            var panelIds = new HashSet<string>(StringComparer.Ordinal);

            if (data.entries != null)
            {
                for (int index = 0; index < data.entries.Length; index++)
                {
                    DashboardEntry entry = ParseEntry(
                        data.entries[index],
                        moduleId,
                        source.SourcePath,
                        documentationRoot,
                        data.schemaVersion,
                        index,
                        errors);
                    if (entry == null)
                        continue;
                    if (!entryIds.Add(entry.Id))
                        errors.Add("entries contains duplicate id '" + entry.Id + "'.");
                    entries.Add(entry);
                }
            }

            if (data.panels != null)
            {
                for (int index = 0; index < data.panels.Length; index++)
                {
                    DashboardPanel panel = ParsePanel(data.panels[index], moduleId, source.SourcePath, index, errors);
                    if (panel == null)
                        continue;
                    if (!panelIds.Add(panel.Id))
                        errors.Add("panels contains duplicate id '" + panel.Id + "'.");
                    panels.Add(panel);
                }
            }

            if (errors.Count > 0)
            {
                diagnostics.Add(Error(
                    "descriptor-invalid",
                    string.Join(" ", errors.Distinct()),
                    source.SourcePath,
                    moduleId));
                return null;
            }

            if (!isV2)
            {
                diagnostics.Add(new DashboardDiagnostic(
                    DashboardDiagnosticSeverity.Warning,
                    "legacy-schema-v1",
                    "Schema v1 entry execution is deprecated and supported only through Dashboard 4.x.",
                    source.SourcePath,
                    moduleId));
            }

            return new DashboardModule(
                moduleId,
                displayName,
                data.description ?? string.Empty,
                data.order,
                documentationPath,
                documentationUrl,
                source,
                entries,
                panels: panels,
                schemaVersion: data.schemaVersion,
                scope: scope,
                projectId: projectId,
                projectDisplayName: projectDisplayName);
        }

        private static DashboardEntry ParseEntry(
            DashboardEntryData data,
            string moduleId,
            string sourcePath,
            string documentationRoot,
            int schemaVersion,
            int index,
            List<string> errors)
        {
            if (data == null)
            {
                errors.Add("entries[" + index + "] must be an object.");
                return null;
            }

            string prefix = "entries[" + index + "] ";
            string id = Trim(data.id);
            string displayName = Trim(data.displayName);
            string category = Trim(data.category);
            string menuPath = Trim(data.menuPath);
            string confirmation = Trim(data.confirmation);
            string mountModuleId = Trim(data.mountModuleId);
            string section = Trim(data.section);
            string surfaceId = Trim(data.surfaceId);
            string surfaceDisplayName = Trim(data.surfaceDisplayName);
            string surfaceActionLabel = Trim(data.surfaceActionLabel);
            string usage = Trim(data.usage);
            string providerId = Trim(data.providerId);
            string actionId = Trim(data.actionId);
            bool isV2 = schemaVersion == 2;

            if (!EntryIdPattern.IsMatch(id))
                errors.Add(prefix + "id must be lowercase kebab-case.");
            if (string.IsNullOrEmpty(displayName))
                errors.Add(prefix + "displayName is required.");
            if (ContainsMarkup(data.description))
                errors.Add(prefix + "description must not contain markup.");
            if (ContainsMarkup(usage))
                errors.Add(prefix + "usage must not contain markup.");
            if (!string.IsNullOrEmpty(mountModuleId) && !ModuleIdPattern.IsMatch(mountModuleId))
                errors.Add(prefix + "mountModuleId must be a lowercase ASCII stable ID.");
            if (!string.IsNullOrEmpty(surfaceId) && !EntryIdPattern.IsMatch(surfaceId))
                errors.Add(prefix + "surfaceId must be lowercase kebab-case.");
            if (ContainsMarkup(section))
                errors.Add(prefix + "section must not contain markup.");
            if (ContainsMarkup(surfaceDisplayName))
                errors.Add(prefix + "surfaceDisplayName must not contain markup.");
            if (ContainsMarkup(surfaceActionLabel))
                errors.Add(prefix + "surfaceActionLabel must not contain markup.");
            if (!(isV2 ? CategoriesV2 : LegacyCategories).Contains(category))
                errors.Add(prefix + "category is invalid.");
            if (!TryParseKind(data.kind, out DashboardEntryKind kind))
                errors.Add(prefix + "kind is invalid.");
            if (!TryParseSafety(data.safety, out DashboardEntrySafety safety))
                errors.Add(prefix + "safety is invalid.");
            if (!TryParseAvailability(data.availability, out DashboardEntryAvailability availability))
                errors.Add(prefix + "availability is invalid.");
            if (kind == DashboardEntryKind.Window && safety != DashboardEntrySafety.Navigation)
                errors.Add(prefix + "window entries must use navigation safety.");
            if ((safety == DashboardEntrySafety.ProjectWrite || safety == DashboardEntrySafety.Destructive) &&
                string.IsNullOrEmpty(confirmation))
            {
                errors.Add(prefix + "confirmation is required for write-capable entries.");
            }

            DashboardEntryExecutionKind executionKind = DashboardEntryExecutionKind.LegacyMenu;
            DashboardEntryVisibility visibility = DashboardEntryVisibility.Primary;
            DashboardEntryContentType contentType = DashboardEntryContentType.Action;
            if (isV2)
            {
                if (!string.IsNullOrEmpty(menuPath))
                    errors.Add(prefix + "menuPath is not allowed in schema v2.");
                if (!string.Equals(Trim(data.executionKind), "provider", StringComparison.Ordinal))
                    errors.Add(prefix + "executionKind must be provider in schema v2.");
                else
                    executionKind = DashboardEntryExecutionKind.Provider;
                if (!ModuleIdPattern.IsMatch(providerId))
                    errors.Add(prefix + "providerId must be a lowercase ASCII stable ID.");
                if (!EntryIdPattern.IsMatch(actionId))
                    errors.Add(prefix + "actionId must be lowercase kebab-case.");
                if (!TryParseVisibility(data.visibility, out visibility))
                    errors.Add(prefix + "visibility is invalid.");
                if (!TryParseContentType(data.contentType, out contentType))
                    errors.Add(prefix + "contentType must be action or reference.");
                if (safety == DashboardEntrySafety.Destructive && visibility != DashboardEntryVisibility.Maintenance)
                    errors.Add(prefix + "destructive entries must use maintenance visibility.");
                if (safety == DashboardEntrySafety.ProjectWrite && visibility == DashboardEntryVisibility.Primary)
                    errors.Add(prefix + "project-write entries must use advanced or maintenance visibility.");
                if (contentType == DashboardEntryContentType.Reference &&
                    safety != DashboardEntrySafety.Navigation && safety != DashboardEntrySafety.ReadOnly)
                {
                    errors.Add(prefix + "reference entries must use navigation or read-only safety.");
                }
            }
            else if (!IsValidMenuPath(menuPath))
            {
                errors.Add(prefix + "menuPath must be a full path without a shortcut suffix.");
            }

            var legacyKeywords = new List<string>();
            if (data.legacyKeywords != null)
            {
                foreach (string rawKeyword in data.legacyKeywords)
                {
                    string keyword = Trim(rawKeyword);
                    if (string.IsNullOrEmpty(keyword) || ContainsMarkup(keyword))
                    {
                        errors.Add(prefix + "legacyKeywords must contain non-empty text without markup.");
                        continue;
                    }
                    if (!legacyKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase))
                        legacyKeywords.Add(keyword);
                }
            }

            var documentationErrors = new List<string>();
            string documentationPath = isV2
                ? ValidateDocumentationPath(data.documentationPath, documentationRoot, documentationErrors)
                : string.Empty;
            string documentationUrl = isV2
                ? ValidateDocumentationUrl(data.documentationUrl, documentationErrors)
                : string.Empty;
            foreach (string documentationError in documentationErrors)
                errors.Add(prefix + documentationError);

            var replacements = new List<string>();
            if (data.replaces != null)
            {
                foreach (string rawReplacement in data.replaces)
                {
                    string replacement = Trim(rawReplacement);
                    if (!FullEntryIdPattern.IsMatch(replacement))
                    {
                        errors.Add(prefix + "replaces contains invalid full entry ID '" + replacement + "'.");
                        continue;
                    }

                    if (!replacements.Contains(replacement, StringComparer.Ordinal))
                        replacements.Add(replacement);
                }
            }

            return new DashboardEntry(
                moduleId,
                id,
                displayName,
                data.description,
                category,
                kind,
                menuPath,
                data.order,
                safety,
                confirmation,
                availability,
                replacements,
                mountModuleId,
                sourcePath,
                section,
                surfaceId,
                surfaceDisplayName,
                surfaceActionLabel,
                data.surfaceDefault,
                usage,
                executionKind,
                providerId,
                actionId,
                visibility,
                legacyKeywords,
                documentationPath,
                documentationUrl,
                contentType);
        }

        private static DashboardPanel ParsePanel(
            DashboardPanelData data,
            string moduleId,
            string sourcePath,
            int index,
            List<string> errors)
        {
            if (data == null)
            {
                errors.Add("panels[" + index + "] must be an object.");
                return null;
            }

            string prefix = "panels[" + index + "] ";
            string id = Trim(data.id);
            string displayName = Trim(data.displayName);
            string description = Trim(data.description);
            string usage = Trim(data.usage);
            string section = Trim(data.section);
            string providerId = Trim(data.providerId);
            var zeroEngineCapabilityPackages = new List<string>();

            if (data.zeroEngineCapabilityPackages != null)
            {
                foreach (string rawPackageName in data.zeroEngineCapabilityPackages)
                {
                    string packageName = Trim(rawPackageName);
                    if (!ModuleIdPattern.IsMatch(packageName) ||
                        !packageName.StartsWith("com.zerogamestudio.zeroengine.", StringComparison.Ordinal))
                    {
                        errors.Add(prefix +
                                   "zeroEngineCapabilityPackages must contain ZeroEngine package IDs.");
                        continue;
                    }

                    if (!zeroEngineCapabilityPackages.Contains(packageName, StringComparer.Ordinal))
                        zeroEngineCapabilityPackages.Add(packageName);
                }
            }

            if (!EntryIdPattern.IsMatch(id))
                errors.Add(prefix + "id must be lowercase kebab-case.");
            if (string.IsNullOrEmpty(displayName))
                errors.Add(prefix + "displayName is required.");
            if (ContainsMarkup(displayName) || ContainsMarkup(description) || ContainsMarkup(usage) || ContainsMarkup(section))
                errors.Add(prefix + "display text must not contain markup.");
            if (!ModuleIdPattern.IsMatch(providerId))
                errors.Add(prefix + "providerId must be a lowercase ASCII stable ID.");
            if (!TryParseSafety(data.safety, out DashboardEntrySafety safety))
                errors.Add(prefix + "safety is invalid.");
            if (!TryParseAvailability(data.availability, out DashboardEntryAvailability availability))
                errors.Add(prefix + "availability is invalid.");

            return new DashboardPanel(
                moduleId,
                id,
                displayName,
                description,
                usage,
                section,
                providerId,
                data.order,
                safety,
                availability,
                sourcePath,
                zeroEngineCapabilityPackages);
        }
    }
}
