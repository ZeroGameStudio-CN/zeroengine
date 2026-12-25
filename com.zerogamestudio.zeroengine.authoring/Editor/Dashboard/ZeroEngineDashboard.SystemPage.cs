using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private void DrawSystem()
        {
            _systemScroll = BeginStableVerticalScrollView(_systemScroll);
            DashboardDiagnostic[] diagnostics = _catalog.Diagnostics
                .Concat(_runtimeDiagnostics.Values)
                .Where(DiagnosticMatchesSearch)
                .OrderByDescending(item => item.Severity)
                .ThenBy(item => item.SourcePath, StringComparer.Ordinal)
                .ThenBy(item => item.Code, StringComparer.Ordinal)
                .ToArray();
            int totalDiagnosticCount = _catalog.Diagnostics.Count + _runtimeDiagnostics.Count;

            DrawPageTitle(DashboardText.System, DashboardText.SystemSubtitle);
            using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card))
            {
                if (totalDiagnosticCount == 0)
                {
                    DrawStatusLabel(DashboardText.Healthy, SuccessColor);
                    GUILayout.Label(DashboardText.HealthyDescription, EditorStyles.wordWrappedMiniLabel);
                }
                else
                {
                    DrawStatusLabel(DashboardText.IssuesRequireAttention(totalDiagnosticCount), WarningColor);
                }
                EditorGUILayout.Space(EditorUiTokens.SpaceXs);
                using (new EditorGUILayout.HorizontalScope())
                {
                    int actionCount = _catalog.VisibleModules.Sum(module => module.VisibleActions.Count);
                    int panelCount = _catalog.VisibleWorkspaceModules.Sum(module => module.Panels.Count);
                    DrawInlineMetric(DashboardText.ModuleCount(_catalog.VisibleModules.Count), AccentColor);
                    DrawInlineMetric(DashboardText.ToolCount(actionCount), SuccessColor);
                    DrawInlineMetric(DashboardText.PanelCount(panelCount), AccentColor);
                }
            }

            foreach (DashboardDiagnostic diagnostic in diagnostics)
            {
                MessageType type = diagnostic.Severity == DashboardDiagnosticSeverity.Error
                    ? MessageType.Error
                    : MessageType.Warning;
                string title = "[" + DiagnosticSeverityLabel(diagnostic.Severity) + "] " + diagnostic.Code;
                EditorGUILayout.HelpBox(title + "\n" + diagnostic.Message, type);
                if (!string.IsNullOrEmpty(diagnostic.SourcePath))
                    EditorGUILayout.SelectableLabel(diagnostic.SourcePath, EditorStyles.miniLabel, GUILayout.Height(16));
                if (!string.IsNullOrEmpty(diagnostic.MenuPath))
                    EditorGUILayout.SelectableLabel(diagnostic.MenuPath, EditorStyles.miniLabel, GUILayout.Height(16));
            }

            SystemPackageView[] packages = _systemPackageViews
                .Where(SystemPackageMatchesSearch)
                .ToArray();
            SystemPackageView[] issuePackages = packages.Where(item => item.HasDescriptorError).ToArray();
            SystemPackageView[] connectedPackages = packages
                .Where(item => !item.HasDescriptorError && item.Installed != null && item.Module != null)
                .ToArray();
            SystemPackageView[] packagesWithoutEntry = packages
                .Where(item => !item.HasDescriptorError && item.Installed != null && item.Module == null)
                .ToArray();
            SystemPackageView[] availablePackages = packages
                .Where(item => item.Installed == null)
                .ToArray();
            int installedPackageCount = packages.Count(item => item.Installed != null);
            _showInstalledPackages = EditorUiGUILayout.Disclosure(
                _showInstalledPackages,
                new GUIContent(
                    DashboardText.PackageCatalog(packages.Length),
                    DashboardText.PackageCatalogTooltip));
            if (_showInstalledPackages)
            {
                using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        DrawInlineMetric(DashboardText.InstalledCount(installedPackageCount), AccentColor);
                        DrawInlineMetric(DashboardText.ConnectedPackageCount(connectedPackages.Length), SuccessColor);
                        DrawInlineMetric(DashboardText.AvailablePackageCount(availablePackages.Length), AccentColor);
                    }
                    if (_packageOperation != null)
                        EditorGUILayout.HelpBox(DashboardText.PackageOperationRunning(_packageOperationLabel), MessageType.Info);
                    else if (!string.IsNullOrEmpty(_packageOperationMessage))
                        EditorGUILayout.HelpBox(_packageOperationMessage, _packageOperationMessageType);
                    EditorGUILayout.Space(EditorUiTokens.SpaceXs);
                    DrawSystemPackageGroup(
                        issuePackages,
                        ref _showPackageIssues,
                        DashboardText.PackageIssues(issuePackages.Length),
                        DashboardText.PackageIssuesTooltip);
                    DrawSystemPackageGroup(
                        connectedPackages,
                        ref _showConnectedPackages,
                        DashboardText.ConnectedPackages(connectedPackages.Length),
                        DashboardText.ConnectedPackagesTooltip);
                    DrawSystemPackageGroup(
                        packagesWithoutEntry,
                        ref _showPackagesWithoutWorkspaceEntry,
                        DashboardText.PackagesWithoutWorkspaceEntry(packagesWithoutEntry.Length),
                        DashboardText.PackagesWithoutWorkspaceEntryTooltip);
                    DrawSystemPackageGroup(
                        availablePackages,
                        ref _showAvailablePackages,
                        DashboardText.AvailablePackages(availablePackages.Length),
                        DashboardText.AvailablePackagesTooltip);
                }
            }

            DashboardModule[] projectModules = _catalog.Modules
                .Where(module => module.Source.Kind == DashboardSourceKind.Project)
                .Where(ModuleMatchesSearch)
                .ToArray();
            _showProjectAdapters = EditorUiGUILayout.Disclosure(
                _showProjectAdapters,
                new GUIContent(
                    DashboardText.ProjectAdapters(projectModules.Length),
                    DashboardText.ProjectAdaptersTooltip));
            if (_showProjectAdapters)
            {
                using (new EditorGUILayout.VerticalScope(EditorUiStyles.Card))
                {
                    foreach (DashboardModule module in projectModules)
                    {
                        EditorUiGUILayout.ActionRow(
                            new GUIContent(module.DisplayName, module.Description),
                            new GUIContent(
                                DashboardText.ContributedTools(module.OwnedVisibleEntries.Count(entry => !entry.IsReference)),
                                module.Description));
                    }
                }
            }
            EndStableVerticalScrollView(ref _systemScrollHasVerticalOverflow);
        }

        private SystemPackageView[] BuildSystemPackageViews(DashboardCatalog catalog)
        {
            DashboardInstalledPackage[] installedPackages = catalog.InstalledPackages
                .Where(package => package != null)
                .ToArray();
            var installedByName = installedPackages.ToDictionary(package => package.Name, StringComparer.Ordinal);
            if (!installedByName.TryGetValue("com.zerogamestudio.zeroengine.authoring", out DashboardInstalledPackage dashboardPackage))
                installedByName.TryGetValue("com.zerogamestudio.zeroengine.dashboard", out dashboardPackage);
            string dashboardPackageId = dashboardPackage?.PackageId ?? string.Empty;
            var result = new List<SystemPackageView>();

            foreach (DashboardKnownPackage knownPackage in DashboardPackageCatalog.KnownPackages)
            {
                installedByName.TryGetValue(knownPackage.Name, out DashboardInstalledPackage installedPackage);
                DashboardModule module = FindPackageModule(catalog, knownPackage.Name);
                bool hasDescriptorError = installedPackage != null && HasPackageDescriptorError(catalog, installedPackage);
                DashboardPackageInstallPlan installPlan = null;
                string installUnavailableReason = string.Empty;
                bool canRemove = false;
                string removeUnavailableReason = string.Empty;
                if (installedPackage == null)
                {
                    DashboardPackageCatalog.TryCreateInstallPlan(
                        dashboardPackageId,
                        knownPackage.Name,
                        installedPackages,
                        out installPlan,
                        out installUnavailableReason);
                }
                else
                {
                    canRemove = DashboardPackageCatalog.CanRemove(
                        installedPackage,
                        installedPackages,
                        out removeUnavailableReason);
                }
                result.Add(new SystemPackageView(
                    knownPackage,
                    installedPackage,
                    module,
                    hasDescriptorError,
                    installPlan,
                    installUnavailableReason,
                    canRemove,
                    removeUnavailableReason));
            }

            foreach (DashboardInstalledPackage package in installedPackages
                         .Where(ShouldShowInstalledPackage)
                         .Where(package => !DashboardPackageCatalog.TryGet(package.Name, out _))
                         .OrderBy(package => package.DisplayName, StringComparer.Ordinal))
            {
                DashboardModule module = FindPackageModule(catalog, package.Name);
                result.Add(new SystemPackageView(
                    null,
                    package,
                    module,
                    HasPackageDescriptorError(catalog, package),
                    null,
                    DashboardText.ExternalPackageActionUnavailable,
                    false,
                    DashboardText.ExternalPackageActionUnavailable));
            }

            return result.ToArray();
        }

        private static DashboardModule FindPackageModule(DashboardCatalog catalog, string packageName)
        {
            return catalog.Modules.FirstOrDefault(item =>
                item.Source.Kind == DashboardSourceKind.Package &&
                string.Equals(item.Source.PackageName, packageName, StringComparison.Ordinal));
        }

        private static bool HasPackageDescriptorError(DashboardCatalog catalog, DashboardInstalledPackage package)
        {
            return catalog.Diagnostics.Any(item => IsBelow(item.SourcePath, package.ResolvedPath));
        }

        private void DrawSystemPackageGroup(
            IReadOnlyList<SystemPackageView> packages,
            ref bool expanded,
            string label,
            string tooltip)
        {
            if (packages.Count == 0)
                return;
            bool searchActive = HasWorkspaceSearch;
            bool visibleExpanded = searchActive || expanded;
            bool nextExpanded = EditorUiGUILayout.Disclosure(
                visibleExpanded,
                new GUIContent(label, searchActive ? DashboardText.PackageSearchExpandedTooltip(tooltip) : tooltip));
            if (!searchActive)
            {
                expanded = nextExpanded;
                visibleExpanded = nextExpanded;
            }
            if (!visibleExpanded)
                return;

            for (int index = 0; index < packages.Count; index++)
            {
                DrawSystemPackage(packages[index]);
                if (index < packages.Count - 1)
                    EditorUiGUILayout.AccentLine(EditorUiPalette.Current.Border, 1f);
            }
            EditorGUILayout.Space(EditorUiTokens.SpaceXs);
        }

        private void DrawSystemPackage(SystemPackageView view)
        {
            DashboardInstalledPackage package = view.Installed;
            DashboardModule module = view.Module;
            string status = view.HasDescriptorError
                ? DashboardText.InstalledDescriptorIssue
                : package != null && module != null
                    ? DashboardText.InstalledWorkspaceContent(
                        view.ToolCount,
                        view.PanelCount,
                        view.ReferenceCount)
                    : package != null
                        ? DashboardText.InstalledWithoutWorkspaceEntry
                        : view.Known.Recommended
                            ? view.Known.AutomaticallyConnects
                                ? DashboardText.AvailableWithWorkspaceEntry
                                : DashboardText.AvailableWithoutWorkspaceEntry
                            : DashboardText.RetiredPackage;
            string statusTooltip = view.HasDescriptorError
                ? DashboardText.InstalledDescriptorIssueTooltip
                : package != null && module != null
                    ? DashboardText.InstalledWorkspaceContentTooltip
                    : package != null
                        ? DashboardText.InstalledWithoutWorkspaceEntryTooltip
                        : view.Known.Recommended
                            ? view.Known.AutomaticallyConnects
                                ? DashboardText.AvailableWithWorkspaceEntryTooltip
                                : DashboardText.AvailableWithoutWorkspaceEntryTooltip
                            : DashboardText.RetiredPackageTooltip;
            Color statusColor = view.HasDescriptorError
                ? WarningColor
                : package != null && module != null
                    ? SuccessColor
                    : package == null && view.Known.Recommended
                        ? AccentColor
                        : EditorUiPalette.Current.MutedText;
            string packageName = package?.Name ?? view.Known.Name;
            string packageTooltip = package == null
                ? DashboardText.AvailablePackageTooltip(packageName)
                : DashboardText.InstalledPackageTooltip(package.Name, package.ResolvedPath);
            string versionLabel = package == null ? DashboardText.NotInstalled : DashboardText.PackageVersion(package.Version);
            var versionContent = new GUIContent(
                versionLabel,
                package == null ? DashboardText.NotInstalledTooltip : DashboardText.PackageVersionTooltip(package.Version));

            using (new EditorGUILayout.VerticalScope(EditorUiStyles.ActionRow))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUILayout.VerticalScope(GUILayout.ExpandWidth(true)))
                    {
                        GUILayout.Label(new GUIContent(view.DisplayName, packageTooltip), EditorStyles.boldLabel);
                        GUILayout.Label(new GUIContent(view.Description, packageTooltip), EditorStyles.wordWrappedMiniLabel);
                        GUILayout.Label(new GUIContent(packageName, packageTooltip), EditorStyles.miniLabel);
                    }
                    GUILayout.Space(EditorUiTokens.SpaceMd);
                    float versionWidth = Mathf.Clamp(EditorUiStyles.Chip.CalcSize(versionContent).x + 4f, 56f, 112f);
                    EditorUiGUILayout.Chip(versionContent, GUILayout.Width(versionWidth));
                }
                DrawStatusLabel(new GUIContent(status, statusTooltip), statusColor);
                DrawSystemPackageAction(view);
            }
        }

        private void DrawSystemPackageAction(SystemPackageView view)
        {
            if (_packageOperation != null)
                return;

            using (new EditorGUILayout.HorizontalScope())
            {
                if (view.Installed == null)
                {
                    if (view.InstallPlan == null)
                    {
                        DrawStatusLabel(view.InstallUnavailableReason, EditorUiPalette.Current.MutedText);
                        return;
                    }

                    GUILayout.FlexibleSpace();
                    string label = view.Known.AutomaticallyConnects
                        ? DashboardText.InstallAndConnect
                        : DashboardText.InstallWithoutWorkspaceEntry;
                    string tooltip = view.Known.AutomaticallyConnects
                        ? DashboardText.InstallAndConnectTooltip
                        : DashboardText.InstallWithoutWorkspaceEntryTooltip;
                    if (GUILayout.Button(new GUIContent(label, tooltip), GUILayout.Width(132f)))
                        BeginInstallPackage(view);
                    return;
                }

                if (!view.CanRemove)
                {
                    DrawStatusLabel(view.RemoveUnavailableReason, EditorUiPalette.Current.MutedText);
                    return;
                }

                DrawStatusLabel(DashboardText.RemovePackageWarning, WarningColor);
                GUILayout.FlexibleSpace();
                if (EditorUiGUILayout.DestructiveButton(
                        new GUIContent(DashboardText.Uninstall, DashboardText.UninstallTooltip),
                        GUILayout.Width(72f)))
                {
                    BeginRemovePackage(view);
                }
            }
        }

        private void BeginInstallPackage(SystemPackageView view)
        {
            DashboardPackageInstallPlan plan = view.InstallPlan;
            if (plan == null)
                return;

            string message = DashboardText.ConfirmInstallPackage(
                view.DisplayName,
                plan.PackageUrls.Count,
                view.Known.AutomaticallyConnects);
            if (!EditorUtility.DisplayDialog(
                    DashboardText.InstallPackageTitle,
                    message,
                    DashboardText.Install,
                    DashboardText.Cancel))
            {
                return;
            }

            BeginPackageOperation(
                DashboardText.InstallPackageOperation(view.DisplayName),
                plan.PackageUrls.ToArray(),
                Array.Empty<string>());
        }

        private void BeginRemovePackage(SystemPackageView view)
        {
            DashboardInstalledPackage package = view.Installed;
            if (package == null || !view.CanRemove)
                return;

            if (!EditorUtility.DisplayDialog(
                    DashboardText.UninstallPackageTitle,
                    DashboardText.ConfirmUninstallPackage(view.DisplayName),
                    DashboardText.Uninstall,
                    DashboardText.Cancel))
            {
                return;
            }

            BeginPackageOperation(
                DashboardText.UninstallPackageOperation(view.DisplayName),
                Array.Empty<string>(),
                new[] { package.Name });
        }

        private void BeginPackageOperation(string label, string[] packagesToAdd, string[] packagesToRemove)
        {
            try
            {
                _packageOperation = Client.AddAndRemove(packagesToAdd, packagesToRemove);
                _packageOperationLabel = label;
                _packageOperationMessage = string.Empty;
            }
            catch (Exception exception)
            {
                _packageOperation = null;
                _packageOperationLabel = string.Empty;
                _packageOperationMessage = DashboardText.PackageOperationFailed(label, exception.Message);
                _packageOperationMessageType = MessageType.Error;
            }
            Repaint();
        }

        private void PollPackageOperation()
        {
            if (_packageOperation == null || !_packageOperation.IsCompleted)
                return;

            AddAndRemoveRequest completedRequest = _packageOperation;
            string label = _packageOperationLabel;
            _packageOperation = null;
            _packageOperationLabel = string.Empty;
            if (completedRequest.Error == null)
            {
                _packageOperationMessage = DashboardText.PackageOperationSucceeded(label);
                _packageOperationMessageType = MessageType.Info;
                InvalidateAndQueueCatalogRefresh();
            }
            else
            {
                _packageOperationMessage = DashboardText.PackageOperationFailed(label, completedRequest.Error.message);
                _packageOperationMessageType = MessageType.Error;
            }
            Repaint();
        }

        private static void DrawStatusLabel(GUIContent content, Color color, params GUILayoutOption[] options)
        {
            Color previous = GUI.contentColor;
            GUI.contentColor = color;
            GUILayout.Label(content, EditorStyles.miniBoldLabel, options);
            GUI.contentColor = previous;
        }

        private sealed class SystemPackageView
        {
            internal SystemPackageView(
                DashboardKnownPackage known,
                DashboardInstalledPackage installed,
                DashboardModule module,
                bool hasDescriptorError,
                DashboardPackageInstallPlan installPlan,
                string installUnavailableReason,
                bool canRemove,
                string removeUnavailableReason)
            {
                Known = known;
                Installed = installed;
                Module = module;
                HasDescriptorError = hasDescriptorError;
                InstallPlan = installPlan;
                InstallUnavailableReason = installUnavailableReason ?? string.Empty;
                CanRemove = canRemove;
                RemoveUnavailableReason = removeUnavailableReason ?? string.Empty;
                ToolCount = module?.VisibleActions.Count ?? 0;
                PanelCount = module?.Panels.Count ?? 0;
                ReferenceCount = module?.VisibleReferences.Count ?? 0;
            }

            internal DashboardKnownPackage Known { get; }
            internal DashboardInstalledPackage Installed { get; }
            internal DashboardModule Module { get; }
            internal bool HasDescriptorError { get; }
            internal DashboardPackageInstallPlan InstallPlan { get; }
            internal string InstallUnavailableReason { get; }
            internal bool CanRemove { get; }
            internal string RemoveUnavailableReason { get; }
            internal int ToolCount { get; }
            internal int PanelCount { get; }
            internal int ReferenceCount { get; }
            internal string DisplayName => Known?.DisplayName ?? Installed?.DisplayName ?? string.Empty;
            internal string Description => Known?.Description ?? Module?.Description ?? DashboardText.ExternalPackageDescription;
        }
    }
}
