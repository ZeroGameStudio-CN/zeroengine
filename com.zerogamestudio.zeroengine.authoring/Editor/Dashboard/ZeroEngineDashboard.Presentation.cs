using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private bool ShouldShowInstalledPackage(DashboardInstalledPackage package)
        {
            if (package.Name.StartsWith("com.zerogamestudio.zeroengine", StringComparison.Ordinal) ||
                string.Equals(package.Name, "com.zerogamestudio.analytics", StringComparison.Ordinal))
            {
                return true;
            }

            if (_catalog.Modules.Any(module =>
                    module.Source.Kind == DashboardSourceKind.Package &&
                    string.Equals(module.Source.PackageName, package.Name, StringComparison.Ordinal)))
            {
                return true;
            }

            return _catalog.Diagnostics.Any(item => IsBelow(item.SourcePath, package.ResolvedPath));
        }

        private bool SystemPackageMatchesSearch(SystemPackageView view)
        {
            if (string.IsNullOrEmpty(_search))
                return true;
            DashboardInstalledPackage package = view.Installed;
            DashboardModule module = view.Module;
            return Matches(view.DisplayName) ||
                   Matches(view.Description) ||
                   Matches(view.Known?.Name) ||
                   (package != null && (Matches(package.Name) ||
                                       Matches(package.DisplayName) ||
                                       Matches(package.Version))) ||
                   (module != null && ModuleMatchesSearch(module)) ||
                   (package != null && _catalog.Diagnostics.Any(item =>
                       IsBelow(item.SourcePath, package.ResolvedPath) && DiagnosticMatchesSearch(item)));
        }

        private bool ModuleMatchesSearch(DashboardModule module)
        {
            return ModuleTextMatchesSearch(module) || module.VisibleSurfaces.Any(SurfaceMatchesSearch);
        }

        private bool ModuleTextMatchesSearch(DashboardModule module)
        {
            return Matches(module.DisplayName) || Matches(module.Description) || Matches(module.ModuleId) ||
                   Matches(module.ProjectId) || Matches(module.ProjectDisplayName);
        }

        private bool EntryMatchesSearch(DashboardEntry entry)
        {
            return Matches(entry.DisplayName) ||
                   Matches(entry.Description) ||
                   Matches(entry.Usage) ||
                   Matches(entry.Category) ||
                   Matches(entry.Section) ||
                   Matches(entry.SurfaceDisplayName) ||
                   Matches(entry.SurfaceActionLabel) ||
                   Matches(entry.MenuPath) ||
                   Matches(entry.ProviderId) ||
                   Matches(entry.ActionId) ||
                   Matches(entry.DocumentationPath) ||
                   Matches(entry.DocumentationUrl) ||
                   (entry.IsReference && Matches(DashboardText.ReferenceResults)) ||
                   entry.LegacyKeywords.Any(Matches) ||
                   Matches(entry.FullId) ||
                   Matches(entry.ModuleId);
        }

        private bool SurfaceMatchesSearch(DashboardSurface surface)
        {
            return Matches(surface.DisplayName) ||
                   Matches(surface.Description) ||
                   Matches(surface.Section) ||
                   surface.Entries.Any(EntryMatchesSearch);
        }

        private string GetMountedOwnerLabel(DashboardEntry entry)
        {
            if (string.Equals(entry.ModuleId, entry.DisplayModuleId, StringComparison.Ordinal))
                return string.Empty;
            DashboardModule owner = _catalog.Modules.FirstOrDefault(module =>
                string.Equals(module.ModuleId, entry.ModuleId, StringComparison.Ordinal));
            return owner == null ? entry.ModuleId : owner.DisplayName;
        }

        private string SurfaceContextLabel(DashboardSurface surface)
        {
            string[] owners = surface.Entries
                .Select(GetMountedOwnerLabel)
                .Where(value => !string.IsNullOrEmpty(value))
                .Select(value => value.StartsWith("POB", StringComparison.OrdinalIgnoreCase) ? "POB" : value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return string.Join(" · ", owners);
        }

        private static void DrawInlineMetric(string text, Color color)
        {
            DrawStatusLabel("●", color, GUILayout.Width(12f));
            GUILayout.Label(text, EditorStyles.miniLabel);
            GUILayout.Space(EditorUiTokens.SpaceSm);
        }

        private void DrawPageTitle(string title, string subtitle)
        {
            EditorUiGUILayout.AccentLine(AccentColor);
            GUILayout.Label(title, EditorUiStyles.SectionTitle);
            GUILayout.Label(subtitle, EditorUiStyles.HeaderSubtitle);
            EditorGUILayout.Space(5f);
        }

        private static void DrawStatusLabel(string text, Color color, params GUILayoutOption[] options)
        {
            Color previous = GUI.contentColor;
            GUI.contentColor = color;
            GUILayout.Label(text, EditorStyles.miniBoldLabel, options);
            GUI.contentColor = previous;
        }

        private bool DiagnosticMatchesSearch(DashboardDiagnostic diagnostic)
        {
            return Matches(diagnostic.Code) ||
                   Matches(diagnostic.Message) ||
                   Matches(diagnostic.SourcePath) ||
                   Matches(diagnostic.ModuleId) ||
                   Matches(diagnostic.EntryId) ||
                   Matches(diagnostic.MenuPath);
        }

        private bool Matches(string value)
        {
            return !HasWorkspaceSearch ||
                   (!string.IsNullOrEmpty(value) && value.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool IsAvailable(DashboardEntry entry)
        {
            return entry.Availability == DashboardEntryAvailability.Always ||
                   (entry.Availability == DashboardEntryAvailability.EditMode && !EditorApplication.isPlaying) ||
                   (entry.Availability == DashboardEntryAvailability.PlayMode && EditorApplication.isPlaying);
        }

        private static string SafetyLabel(DashboardEntrySafety safety)
        {
            switch (safety)
            {
                case DashboardEntrySafety.ReadOnly: return DashboardText.ReadOnly;
                case DashboardEntrySafety.ProjectWrite: return DashboardText.ProjectWrite;
                case DashboardEntrySafety.Destructive: return DashboardText.Destructive;
                default: return DashboardText.Navigation;
            }
        }

        private static void DrawSafetyStatus(DashboardEntrySafety safety)
        {
            DrawMetadataStatus(SafetyStatusContent(safety), SafetyColor(safety));
        }

        private static GUIContent SafetyStatusContent(DashboardEntrySafety safety)
        {
            return MetadataStatusContent(SafetyLabel(safety), SafetyTooltip(safety));
        }

        private static void DrawMetadataStatus(GUIContent content, Color color)
        {
            Color previous = GUI.contentColor;
            GUI.contentColor = color;
            GUILayout.Label(content, EditorStyles.miniBoldLabel);
            GUI.contentColor = previous;
        }

        private static GUIContent MetadataStatusContent(string label, string tooltip)
        {
            return new GUIContent("● " + label, tooltip);
        }

        internal static DashboardWorkspaceOriginPresentation ResolveWorkspaceModuleOrigin(
            DashboardModule module,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            if (module == null)
                return new DashboardWorkspaceOriginPresentation("EXT", "外部模块", "归属：外部模块");

            string packageName = module.Source.PackageName;
            string projectName = ProjectOriginName(module);
            if (module.Source.Kind == DashboardSourceKind.Project)
            {
                return new DashboardWorkspaceOriginPresentation(
                    projectName,
                    projectName,
                    BuildWorkspaceModuleOriginTooltip(module, projectName));
            }

            bool projectOwnedPackage = module.Scope == DashboardModuleScope.Project ||
                                       IsPobProjectPackage(packageName);
            if (projectOwnedPackage)
            {
                string[] capabilityPackages = ResolveZeroEngineCapabilityDependencies(
                    packageName,
                    installedPackages);
                if (capabilityPackages.Length > 0)
                    return BuildProjectAdapterOrigin(module, capabilityPackages, installedPackages);

                return new DashboardWorkspaceOriginPresentation(
                    projectName,
                    projectName,
                    BuildWorkspaceModuleOriginTooltip(module, projectName));
            }

            if (IsZeroEnginePackage(packageName))
            {
                const string zeroEngineLabel = "ZE";
                return new DashboardWorkspaceOriginPresentation(
                    "ZE",
                    zeroEngineLabel,
                    BuildWorkspaceModuleOriginTooltip(module, zeroEngineLabel));
            }

            if (!string.IsNullOrEmpty(packageName) &&
                packageName.StartsWith("com.zerogamestudio.", StringComparison.Ordinal))
            {
                const string zgsLabel = "ZGS 模块";
                return new DashboardWorkspaceOriginPresentation(
                    "ZGS",
                    zgsLabel,
                    BuildWorkspaceModuleOriginTooltip(module, zgsLabel));
            }

            const string externalLabel = "外部模块";
            return new DashboardWorkspaceOriginPresentation(
                "EXT",
                externalLabel,
                BuildWorkspaceModuleOriginTooltip(module, externalLabel));
        }

        internal static DashboardWorkspaceOriginPresentation ResolveWorkspacePanelOrigin(
            DashboardModule module,
            DashboardPanel panel,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            if (module == null)
                return ResolveWorkspaceModuleOrigin(null, installedPackages);

            string[] declaredCapabilityPackages = (panel?.ZeroEngineCapabilityPackages ?? Array.Empty<string>())
                .Where(IsZeroEngineCapabilityPackage)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return declaredCapabilityPackages.Length == 0
                ? ResolveWorkspaceModuleOrigin(module, installedPackages)
                : BuildProjectAdapterOrigin(module, declaredCapabilityPackages, installedPackages);
        }

        private static DashboardWorkspaceOriginPresentation BuildProjectAdapterOrigin(
            DashboardModule module,
            IReadOnlyList<string> capabilityPackages,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            string projectName = ProjectOriginName(module);
            string capabilityLabel = string.Join(
                "、",
                capabilityPackages.Select(item => CapabilitySourceLabel(item, installedPackages)));
            string sourceLabel = module.Source.Kind == DashboardSourceKind.Package
                ? "来源包：" + module.Source.PackageName
                : "来源模块：" + module.ModuleId;
            string tooltip = "归属：ZE" +
                             "\n能力来源：" + capabilityLabel +
                             "\n项目接入：" + projectName + " 适配" +
                             "\n" + sourceLabel;
            return new DashboardWorkspaceOriginPresentation(
                "ZE",
                "ZE",
                tooltip);
        }

        private static string BuildWorkspaceModuleOriginTooltip(DashboardModule module, string longLabel)
        {
            string sourceLabel = module.Source.Kind == DashboardSourceKind.Package
                ? "来源包：" + module.Source.PackageName
                : "来源模块：" + module.ModuleId;
            return "归属：" + longLabel + "\n" + sourceLabel;
        }

        internal static string BuildWorkspacePanelTooltip(
            DashboardWorkspaceOriginPresentation origin,
            DashboardPanel panel)
        {
            return string.IsNullOrEmpty(panel?.Description)
                ? origin.Tooltip
                : panel.Description + "\n" + origin.Tooltip;
        }

        internal static bool ShouldShowWorkspaceModuleOriginBadge(
            float buttonWidth,
            float titlePreferredWidth,
            float badgeWidth)
        {
            return buttonWidth >= titlePreferredWidth + badgeWidth + WorkspaceOriginBadgeGap + 12f;
        }

        private static string ProjectOriginName(DashboardModule module)
        {
            if (!string.IsNullOrEmpty(module.ProjectDisplayName))
                return module.ProjectDisplayName;
            if (!string.IsNullOrEmpty(module.ProjectId))
                return module.ProjectId;
            if (IsPobProjectPackage(module.Source.PackageName))
                return "POB";
            return "项目";
        }

        private static string[] ResolveZeroEngineCapabilityDependencies(
            string packageName,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            DashboardInstalledPackage owner = FindInstalledPackage(packageName, installedPackages);
            if (owner == null)
                return Array.Empty<string>();

            return owner.Dependencies
                .Where(IsZeroEngineCapabilityPackage)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
        }

        private static string CapabilitySourceLabel(
            string packageName,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            DashboardInstalledPackage package = FindInstalledPackage(packageName, installedPackages);
            if (package == null ||
                string.IsNullOrEmpty(package.DisplayName) ||
                string.Equals(package.DisplayName, packageName, StringComparison.Ordinal))
            {
                return packageName;
            }

            return package.DisplayName + "（" + packageName + "）";
        }

        private static DashboardInstalledPackage FindInstalledPackage(
            string packageName,
            IReadOnlyList<DashboardInstalledPackage> installedPackages)
        {
            if (string.IsNullOrEmpty(packageName) || installedPackages == null)
                return null;

            return installedPackages.FirstOrDefault(
                item => string.Equals(item.Name, packageName, StringComparison.Ordinal));
        }

        private static bool IsZeroEnginePackage(string packageName)
        {
            return string.Equals(packageName, "com.zerogamestudio.zeroengine", StringComparison.Ordinal) ||
                   (!string.IsNullOrEmpty(packageName) &&
                    packageName.StartsWith("com.zerogamestudio.zeroengine.", StringComparison.Ordinal));
        }

        private static bool IsZeroEngineCapabilityPackage(string packageName)
        {
            return IsZeroEnginePackage(packageName) &&
                   !IsZeroEngineInfrastructurePackage(packageName);
        }

        private static bool IsZeroEngineInfrastructurePackage(string packageName)
        {
            return string.Equals(
                       packageName,
                       "com.zerogamestudio.zeroengine",
                       StringComparison.Ordinal) ||
                   string.Equals(
                       packageName,
                       "com.zerogamestudio.zeroengine.core",
                       StringComparison.Ordinal) ||
                   string.Equals(
                       packageName,
                       "com.zerogamestudio.zeroengine.authoring",
                       StringComparison.Ordinal) ||
                   string.Equals(
                       packageName,
                       "com.zerogamestudio.zeroengine.dashboard",
                       StringComparison.Ordinal) ||
                   string.Equals(
                       packageName,
                       "com.zerogamestudio.zeroengine.editor-ui",
                       StringComparison.Ordinal);
        }

        private static bool IsPobProjectPackage(string packageName)
        {
            return !string.IsNullOrEmpty(packageName) &&
                   packageName.StartsWith("com.zerogamestudio.pob.", StringComparison.Ordinal);
        }

        private static Color SafetyColor(DashboardEntrySafety safety)
        {
            EditorUiPalette palette = EditorUiPalette.Current;
            switch (safety)
            {
                case DashboardEntrySafety.ReadOnly: return palette.MutedText;
                case DashboardEntrySafety.ProjectWrite: return palette.Warning;
                case DashboardEntrySafety.Destructive: return palette.Error;
                default: return palette.Accent;
            }
        }

        private static string SafetyTooltip(DashboardEntrySafety safety)
        {
            switch (safety)
            {
                case DashboardEntrySafety.ReadOnly: return DashboardText.ReadOnlyTooltip;
                case DashboardEntrySafety.ProjectWrite: return DashboardText.ProjectWriteTooltip;
                case DashboardEntrySafety.Destructive: return DashboardText.DestructiveTooltip;
                default: return DashboardText.NavigationTooltip;
            }
        }

        private static string SafetyId(DashboardEntrySafety safety)
        {
            switch (safety)
            {
                case DashboardEntrySafety.ReadOnly: return "read-only";
                case DashboardEntrySafety.ProjectWrite: return "project-write";
                case DashboardEntrySafety.Destructive: return "destructive";
                default: return "navigation";
            }
        }

        private static string DiagnosticSeverityLabel(DashboardDiagnosticSeverity severity)
        {
            return severity == DashboardDiagnosticSeverity.Error ? DashboardText.Error : DashboardText.Warning;
        }

        private sealed class SurfaceView
        {
            internal SurfaceView(
                DashboardModule module,
                DashboardSurface surface,
                IReadOnlyList<DashboardEntry> entries,
                DashboardEntry defaultEntry)
            {
                Module = module;
                Surface = surface;
                Entries = entries;
                DefaultEntry = defaultEntry;
            }

            internal DashboardModule Module { get; }
            internal DashboardSurface Surface { get; }
            internal IReadOnlyList<DashboardEntry> Entries { get; }
            internal DashboardEntry DefaultEntry { get; }
        }

        private sealed class WorkspacePanelView
        {
            internal WorkspacePanelView(DashboardModule module, DashboardPanel panel)
            {
                Module = module;
                Panel = panel;
            }

            internal DashboardModule Module { get; }
            internal DashboardPanel Panel { get; }
        }

        private sealed class WorkspaceModuleView
        {
            internal WorkspaceModuleView(DashboardModule module, WorkspacePanelView[] panels)
            {
                Module = module;
                Panels = panels ?? Array.Empty<WorkspacePanelView>();
            }

            internal DashboardModule Module { get; }
            internal WorkspacePanelView[] Panels { get; }
        }

        private sealed class ReferenceView
        {
            internal ReferenceView(DashboardModule module, DashboardEntry entry)
            {
                Module = module;
                Entry = entry;
            }

            internal DashboardModule Module { get; }
            internal DashboardEntry Entry { get; }
        }

        private readonly struct ActionUiState
        {
            internal ActionUiState(bool enabled, bool isChecked, string disabledReason)
            {
                Enabled = enabled;
                IsChecked = isChecked;
                DisabledReason = disabledReason ?? string.Empty;
            }

            internal bool Enabled { get; }
            internal bool IsChecked { get; }
            internal string DisabledReason { get; }
        }

        private static Color AccentColor => EditorUiPalette.Current.Accent;
        private static Color SuccessColor => EditorUiPalette.Current.Success;
        private static Color WarningColor => EditorUiPalette.Current.Warning;
        private static bool IsBelow(string candidate, string root)
        {
            if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(root))
                return false;
            try
            {
                string fullCandidate = Path.GetFullPath(candidate);
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                  Path.DirectorySeparatorChar;
                return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
