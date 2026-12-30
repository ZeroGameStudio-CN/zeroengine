using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Editor.Dashboard
{
    internal enum DashboardSourceKind { Package, Project }
    internal enum DashboardDiagnosticSeverity { Warning, Error }
    internal enum DashboardEntryKind { Window, Command }
    internal enum DashboardEntrySafety { Navigation, ReadOnly, ProjectWrite, Destructive }
    internal enum DashboardEntryAvailability { Always, EditMode, PlayMode }
    internal enum DashboardModuleScope { Universal, Project }
    internal enum DashboardEntryVisibility { Primary, Advanced, Maintenance }
    internal enum DashboardEntryExecutionKind { LegacyMenu, Provider }
    internal enum DashboardEntryContentType { Action, Reference }

    [Serializable]
    internal sealed class DashboardDescriptorData
    {
        public int schemaVersion, order;
        public string moduleId, displayName, description, documentationPath, documentationUrl, scope, projectId, projectDisplayName;
        public DashboardEntryData[] entries;
        public DashboardPanelData[] panels;
    }

    [Serializable]
    internal sealed class DashboardEntryData
    {
        public string id, displayName, description, usage, mountModuleId, category, kind, menuPath, safety, confirmation, availability;
        public string section, surfaceId, surfaceDisplayName, surfaceActionLabel, visibility, executionKind, providerId, actionId;
        public string documentationPath, documentationUrl, contentType;
        public int order;
        public bool surfaceDefault;
        public string[] replaces, legacyKeywords;
    }

    [Serializable]
    internal sealed class DashboardPanelData
    {
        public string id, displayName, description, usage, section, providerId, safety, availability;
        public int order;
        public string[] zeroEngineCapabilityPackages;
    }

    internal sealed class DashboardDescriptorSource
    {
        internal DashboardDescriptorSource(DashboardSourceKind kind, string sourcePath, string rootPath, string packageName, string packageVersion, string json, string readError = null, string projectRootPath = null)
        {
            Kind = kind; SourcePath = sourcePath ?? string.Empty; RootPath = rootPath ?? string.Empty;
            PackageName = packageName ?? string.Empty; PackageVersion = packageVersion ?? string.Empty;
            Json = json; ReadError = readError; ProjectRootPath = projectRootPath ?? RootPath;
        }
        internal DashboardSourceKind Kind { get; }
        internal string SourcePath { get; }
        internal string RootPath { get; }
        internal string PackageName { get; }
        internal string PackageVersion { get; }
        internal string Json { get; }
        internal string ReadError { get; }
        internal string ProjectRootPath { get; }
    }

    internal sealed class DashboardInstalledPackage
    {
        internal DashboardInstalledPackage(string name, string version, string resolvedPath, string displayName = null, string packageId = null, bool isDirectDependency = false, IReadOnlyList<string> dependencies = null)
        {
            Name = name ?? string.Empty; Version = version ?? string.Empty; ResolvedPath = resolvedPath ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Name : displayName.Trim();
            PackageId = packageId ?? string.Empty; IsDirectDependency = isDirectDependency; Dependencies = dependencies ?? Array.Empty<string>();
        }
        internal string Name { get; }
        internal string Version { get; }
        internal string ResolvedPath { get; }
        internal string DisplayName { get; }
        internal string PackageId { get; }
        internal bool IsDirectDependency { get; }
        internal IReadOnlyList<string> Dependencies { get; }
    }

    internal sealed class DashboardDiagnostic
    {
        internal DashboardDiagnostic(DashboardDiagnosticSeverity severity, string code, string message, string sourcePath, string moduleId = null, string entryId = null, string menuPath = null)
        {
            Severity = severity; Code = code ?? string.Empty; Message = message ?? string.Empty; SourcePath = sourcePath ?? string.Empty;
            ModuleId = moduleId ?? string.Empty; EntryId = entryId ?? string.Empty; MenuPath = menuPath ?? string.Empty;
        }
        internal DashboardDiagnosticSeverity Severity { get; }
        internal string Code { get; }
        internal string Message { get; }
        internal string SourcePath { get; }
        internal string ModuleId { get; }
        internal string EntryId { get; }
        internal string MenuPath { get; }
    }

    internal sealed class DashboardEntry
    {
        internal DashboardEntry(
            string moduleId, string id, string displayName, string description, string category, DashboardEntryKind kind,
            string menuPath, int order, DashboardEntrySafety safety, string confirmation, DashboardEntryAvailability availability,
            IReadOnlyList<string> replaces, string mountModuleId, string sourcePath, string section, string surfaceId,
            string surfaceDisplayName, string surfaceActionLabel, bool surfaceDefault, string usage,
            DashboardEntryExecutionKind executionKind = DashboardEntryExecutionKind.LegacyMenu, string providerId = null,
            string actionId = null, DashboardEntryVisibility visibility = DashboardEntryVisibility.Primary,
            IReadOnlyList<string> legacyKeywords = null, string documentationPath = null, string documentationUrl = null,
            DashboardEntryContentType contentType = DashboardEntryContentType.Action)
        {
            ModuleId = moduleId; Id = id; FullId = moduleId + "/" + id; DisplayName = displayName; Description = description ?? string.Empty;
            Category = category; Kind = kind; MenuPath = menuPath ?? string.Empty; Order = order; Safety = safety;
            Confirmation = confirmation ?? string.Empty; Availability = availability; Replaces = replaces ?? Array.Empty<string>();
            MountModuleId = mountModuleId ?? string.Empty; SourcePath = sourcePath; Section = string.IsNullOrEmpty(section) ? "常规" : section;
            SurfaceId = surfaceId ?? string.Empty; SurfaceDisplayName = surfaceDisplayName ?? string.Empty;
            SurfaceActionLabel = surfaceActionLabel ?? string.Empty; SurfaceDefault = surfaceDefault; Usage = usage ?? string.Empty;
            ExecutionKind = executionKind; ProviderId = providerId ?? string.Empty; ActionId = actionId ?? string.Empty;
            Visibility = visibility; LegacyKeywords = legacyKeywords ?? Array.Empty<string>();
            DocumentationPath = documentationPath ?? string.Empty; DocumentationUrl = documentationUrl ?? string.Empty; ContentType = contentType;
        }
        internal string ModuleId { get; }
        internal string Id { get; }
        internal string FullId { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal string Category { get; }
        internal DashboardEntryKind Kind { get; }
        internal string MenuPath { get; }
        internal int Order { get; }
        internal DashboardEntrySafety Safety { get; }
        internal string Confirmation { get; }
        internal DashboardEntryAvailability Availability { get; }
        internal IReadOnlyList<string> Replaces { get; }
        internal string MountModuleId { get; }
        internal string DisplayModuleId => string.IsNullOrEmpty(MountModuleId) ? ModuleId : MountModuleId;
        internal string SourcePath { get; }
        internal string Section { get; }
        internal string SurfaceId { get; }
        internal string SurfaceDisplayName { get; }
        internal string SurfaceActionLabel { get; }
        internal bool SurfaceDefault { get; }
        internal string Usage { get; }
        internal DashboardEntryExecutionKind ExecutionKind { get; }
        internal string ProviderId { get; }
        internal string ActionId { get; }
        internal DashboardEntryVisibility Visibility { get; }
        internal IReadOnlyList<string> LegacyKeywords { get; }
        internal string DocumentationPath { get; }
        internal string DocumentationUrl { get; }
        internal DashboardEntryContentType ContentType { get; }
        internal bool IsReference => ContentType == DashboardEntryContentType.Reference;
        internal bool IsLegacy => ExecutionKind == DashboardEntryExecutionKind.LegacyMenu;
        internal bool Isolated { get; set; }
        internal bool HiddenByReplacement { get; set; }
        internal bool SurfaceGroupingRejected { get; set; }
        internal string EffectiveSurfaceId => string.IsNullOrEmpty(SurfaceId) ? FullId : SurfaceId;
    }

    internal sealed class DashboardSurface
    {
        internal DashboardSurface(IReadOnlyList<DashboardEntry> entries)
        {
            Entries = entries.OrderBy(e => e.Order).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FullId, StringComparer.Ordinal).ToArray();
            var primary = Entries.FirstOrDefault(e => e.SurfaceDefault) ?? Entries[0];
            DefaultEntry = primary; SurfaceId = primary.EffectiveSurfaceId; Section = primary.Section;
            DisplayName = Entries.Select(e => e.SurfaceDisplayName).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? primary.DisplayName;
            Description = primary.Description; Usage = primary.Usage; Order = Entries.Min(e => e.Order);
        }
        internal string SurfaceId { get; }
        internal string Section { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal string Usage { get; }
        internal int Order { get; }
        internal DashboardEntry DefaultEntry { get; }
        internal IReadOnlyList<DashboardEntry> Entries { get; }
    }

    internal sealed class DashboardModule
    {
        private readonly IReadOnlyList<DashboardEntry> _visibleEntries;
        internal DashboardModule(
            string moduleId, string displayName, string description, int order, string documentationPath, string documentationUrl,
            DashboardDescriptorSource source, IReadOnlyList<DashboardEntry> entries, IReadOnlyList<DashboardEntry> visibleEntries = null,
            IReadOnlyList<DashboardPanel> panels = null, int schemaVersion = 1, DashboardModuleScope scope = DashboardModuleScope.Universal,
            string projectId = null, string projectDisplayName = null)
        {
            ModuleId = moduleId; DisplayName = displayName; Description = description ?? string.Empty; Order = order;
            DocumentationPath = documentationPath ?? string.Empty; DocumentationUrl = documentationUrl ?? string.Empty; Source = source;
            Entries = entries ?? Array.Empty<DashboardEntry>(); _visibleEntries = visibleEntries ?? Entries;
            Panels = panels ?? Array.Empty<DashboardPanel>(); SchemaVersion = schemaVersion; Scope = scope;
            ProjectId = projectId ?? string.Empty; ProjectDisplayName = projectDisplayName ?? string.Empty;
        }
        internal string ModuleId { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal int Order { get; }
        internal string DocumentationPath { get; }
        internal string DocumentationUrl { get; }
        internal DashboardDescriptorSource Source { get; }
        internal IReadOnlyList<DashboardEntry> Entries { get; }
        internal IReadOnlyList<DashboardPanel> Panels { get; }
        internal int SchemaVersion { get; }
        internal DashboardModuleScope Scope { get; }
        internal string ProjectId { get; }
        internal string ProjectDisplayName { get; }
        internal bool IsLegacy => SchemaVersion == 1;
        internal IReadOnlyList<DashboardEntry> OwnedVisibleEntries => Entries.Where(e => !e.Isolated && !e.HiddenByReplacement).ToArray();
        internal IReadOnlyList<DashboardEntry> VisibleEntries => _visibleEntries.Where(e => !e.Isolated && !e.HiddenByReplacement).ToArray();
        internal IReadOnlyList<DashboardEntry> VisibleActions => DashboardPresentation.Actions(VisibleEntries);
        internal IReadOnlyList<DashboardEntry> VisibleReferences => DashboardPresentation.References(VisibleEntries);
        internal IReadOnlyList<DashboardSurface> VisibleSurfaces => DashboardPresentation.Surfaces(VisibleEntries);
    }

    internal static class DashboardPresentation
    {
        internal static IReadOnlyList<DashboardEntry> Actions(IEnumerable<DashboardEntry> entries) =>
            (entries ?? Array.Empty<DashboardEntry>()).Where(e => e.ContentType == DashboardEntryContentType.Action).ToArray();
        internal static IReadOnlyList<DashboardEntry> References(IEnumerable<DashboardEntry> entries) =>
            (entries ?? Array.Empty<DashboardEntry>()).Where(e => e.ContentType == DashboardEntryContentType.Reference)
                .OrderBy(e => e.Order).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.FullId, StringComparer.Ordinal).ToArray();
        internal static IReadOnlyList<DashboardSurface> Surfaces(IEnumerable<DashboardEntry> entries) =>
            Actions(entries).GroupBy(e => e.SurfaceGroupingRejected ? e.FullId : e.EffectiveSurfaceId, StringComparer.Ordinal)
                .Select(g => new DashboardSurface(g.ToArray()))
                .OrderBy(s => s.Order).ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.SurfaceId, StringComparer.Ordinal).ToArray();
    }

    internal sealed class DashboardPanel
    {
        internal DashboardPanel(string moduleId, string id, string displayName, string description, string usage, string section, string providerId, int order, DashboardEntrySafety safety, DashboardEntryAvailability availability, string sourcePath, IReadOnlyList<string> zeroEngineCapabilityPackages = null)
        {
            ModuleId = moduleId; Id = id; FullId = moduleId + "/" + id; DisplayName = displayName; Description = description ?? string.Empty;
            Usage = usage ?? string.Empty; Section = string.IsNullOrEmpty(section) ? "常规" : section; ProviderId = providerId;
            Order = order; Safety = safety; Availability = availability; SourcePath = sourcePath;
            ZeroEngineCapabilityPackages = zeroEngineCapabilityPackages ?? Array.Empty<string>();
        }
        internal string ModuleId { get; }
        internal string Id { get; }
        internal string FullId { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal string Usage { get; }
        internal string Section { get; }
        internal string ProviderId { get; }
        internal int Order { get; }
        internal DashboardEntrySafety Safety { get; }
        internal DashboardEntryAvailability Availability { get; }
        internal string SourcePath { get; }
        internal IReadOnlyList<string> ZeroEngineCapabilityPackages { get; }
    }

    internal sealed class DashboardCatalog
    {
        internal static readonly DashboardCatalog Empty = new(Array.Empty<DashboardModule>(), Array.Empty<DashboardInstalledPackage>(), Array.Empty<DashboardDiagnostic>());
        internal DashboardCatalog(IReadOnlyList<DashboardModule> modules, IReadOnlyList<DashboardInstalledPackage> installedPackages, IReadOnlyList<DashboardDiagnostic> diagnostics)
        { Modules = modules ?? Array.Empty<DashboardModule>(); InstalledPackages = installedPackages ?? Array.Empty<DashboardInstalledPackage>(); Diagnostics = diagnostics ?? Array.Empty<DashboardDiagnostic>(); }
        internal IReadOnlyList<DashboardModule> Modules { get; }
        internal IReadOnlyList<DashboardInstalledPackage> InstalledPackages { get; }
        internal IReadOnlyList<DashboardDiagnostic> Diagnostics { get; }
        internal IReadOnlyList<DashboardModule> VisibleModules => Modules.Where(m => m.VisibleEntries.Count > 0).ToArray();
        internal IReadOnlyList<DashboardModule> VisibleWorkspaceModules => Modules.Where(m => m.Panels.Count > 0).ToArray();
    }
}
