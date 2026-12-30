using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine.UIElements;
using ZeroEngine.Editor.Dashboard;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Editor
{
    public sealed partial class ZeroEngineDashboard
    {
        private void RebuildSystemPageIfDirty()
        {
            string key = $"{_catalog.GetHashCode()}|{_catalog.Diagnostics.Count}|{_systemPackageViews.Length}|{string.Join(";", _runtimeDiagnostics.Keys)}|{_packageOperation != null}|{_packageOperationLabel}|{_packageOperationMessage}";
            if (key == _systemPageRenderedKey) return;
            _systemPageRenderedKey = key;
            RebuildSystemPage();
        }

        private void RebuildSystemPage()
        {
            if (_systemScrollView == null) return;
            _systemScrollView.Clear();

            var diagnostics = _catalog.Diagnostics.Concat(_runtimeDiagnostics.Values)
                .OrderByDescending(i => i.Severity).ThenBy(i => i.SourcePath, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal).ToArray();
            int totalIssues = diagnostics.Length;

            // Hero Summary Card
            var hero = new VisualElement(); hero.AddToClassList("ze-dash-sys-card");
            var titleRow = new VisualElement(); titleRow.style.flexDirection = FlexDirection.Row; titleRow.style.justifyContent = Justify.SpaceBetween; titleRow.style.alignItems = Align.Center;
            var heading = new Label(DashboardText.System) { enableRichText = false }; heading.AddToClassList("ze-dash-panel-hdr__title");
            titleRow.Add(heading);
            titleRow.Add(ZeTheme.CreateBadge(totalIssues == 0 ? DashboardText.Healthy : DashboardText.IssuesRequireAttention(totalIssues), totalIssues == 0 ? ZeTone.Success : ZeTone.Warning));
            hero.Add(titleRow);

            var sub = new Label(totalIssues == 0 ? DashboardText.HealthyDescription : DashboardText.SystemSubtitle) { enableRichText = false };
            sub.AddToClassList("ze-dash-ctx-tech"); sub.style.marginTop = 4;
            hero.Add(sub);

            var kpis = new VisualElement(); kpis.AddToClassList("ze-dash-kpi-row");
            AddKpi(kpis, DashboardText.ModuleCount(_catalog.VisibleModules.Count));
            AddKpi(kpis, DashboardText.PanelCount(_catalog.VisibleWorkspaceModules.Sum(m => m.Panels.Count)));
            AddKpi(kpis, DashboardText.ToolCount(_catalog.VisibleModules.Sum(m => m.VisibleActions.Count)));
            AddKpi(kpis, DashboardText.InstalledCount(_systemPackageViews.Count(p => p.Installed != null)));
            hero.Add(kpis);
            _systemScrollView.Add(hero);

            foreach (var d in diagnostics)
            {
                string detail = d.Message + (string.IsNullOrEmpty(d.SourcePath) ? string.Empty : "\n" + d.SourcePath);
                _systemScrollView.Add(new ZeNoticeBanner($"[{(d.Severity == DashboardDiagnosticSeverity.Error ? DashboardText.Error : DashboardText.Warning)}] {d.Code}", detail, d.Severity == DashboardDiagnosticSeverity.Error ? ZeTone.Danger : ZeTone.Warning));
            }

            if (_packageOperation != null)
                _systemScrollView.Add(new ZeNoticeBanner("包操作进行中", DashboardText.PackageOperationRunning(_packageOperationLabel), ZeTone.Info));
            else if (!string.IsNullOrEmpty(_packageOperationMessage))
                _systemScrollView.Add(new ZeNoticeBanner("包操作结果", _packageOperationMessage, _packageOperationMessageType == MessageType.Error ? ZeTone.Danger : ZeTone.Success));

            var issues = _systemPackageViews.Where(i => i.HasDescriptorError).ToArray();
            var connected = _systemPackageViews.Where(i => !i.HasDescriptorError && i.Installed != null && i.Module != null).ToArray();
            var noEntry = _systemPackageViews.Where(i => !i.HasDescriptorError && i.Installed != null && i.Module == null).ToArray();
            var available = _systemPackageViews.Where(i => i.Installed == null).ToArray();

            AddPackageSection(DashboardText.PackageIssues(issues.Length), issues, ZeCategory.Combat, expanded: true);
            AddPackageSection(DashboardText.ConnectedPackages(connected.Length), connected, ZeCategory.Resource, expanded: true);
            AddPackageSection(DashboardText.PackagesWithoutWorkspaceEntry(noEntry.Length), noEntry, ZeCategory.General, expanded: false);
            AddPackageSection(DashboardText.AvailablePackages(available.Length), available, ZeCategory.Timing, expanded: false);

            var projMods = _catalog.Modules.Where(m => m.Source.Kind == DashboardSourceKind.Project).ToArray();
            if (projMods.Length > 0)
            {
                var card = new ZeSectionCard(DashboardText.ProjectAdapters(projMods.Length), ZeCategory.Motion, expanded: false);
                foreach (var m in projMods)
                {
                    var r = new VisualElement(); r.AddToClassList("ze-dash-pkg-row");
                    var top = new VisualElement(); top.AddToClassList("ze-dash-pkg-top");
                    top.Add(new Label(m.DisplayName) { enableRichText = false });
                    top.Add(ZeTheme.CreateBadge(DashboardText.ContributedTools(m.OwnedVisibleEntries.Count(e => !e.IsReference)), ZeTone.Neutral));
                    r.Add(top);
                    if (!string.IsNullOrEmpty(m.Description)) { var dl = new Label(m.Description) { enableRichText = false }; dl.AddToClassList("ze-dash-ctx-tech"); r.Add(dl); }
                    card.Add(r);
                }
                _systemScrollView.Add(card);
            }
        }

        private void AddPackageSection(string title, SystemPackageView[] list, ZeCategory cat, bool expanded)
        {
            if (list.Length == 0) return;
            var card = new ZeSectionCard(title, cat, expanded: expanded);
            foreach (var v in list)
            {
                var row = new VisualElement(); row.AddToClassList("ze-dash-pkg-row");
                var top = new VisualElement(); top.AddToClassList("ze-dash-pkg-top");
                var name = new Label(v.DisplayName) { enableRichText = false }; name.AddToClassList("ze-dash-ctx-val");
                var ver = ZeTheme.CreateBadge(v.Installed == null ? DashboardText.NotInstalled : DashboardText.PackageVersion(v.Installed.Version), v.Installed != null ? ZeTone.Accent : ZeTone.Neutral);
                top.Add(name); top.Add(ver);
                row.Add(top);

                var desc = new Label($"{v.Description}  ·  {v.Installed?.Name ?? v.Known.Name}") { enableRichText = false };
                desc.AddToClassList("ze-dash-ctx-tech");
                row.Add(desc);

                var foot = new VisualElement(); foot.AddToClassList("ze-dash-pkg-foot");
                string status = v.HasDescriptorError ? DashboardText.InstalledDescriptorIssue
                    : v.Installed != null && v.Module != null ? DashboardText.InstalledWorkspaceContent(v.ToolCount, v.PanelCount, v.ReferenceCount)
                    : v.Installed != null ? DashboardText.InstalledWithoutWorkspaceEntry
                    : v.Known.Recommended ? (v.Known.AutomaticallyConnects ? DashboardText.AvailableWithWorkspaceEntry : DashboardText.AvailableWithoutWorkspaceEntry)
                    : DashboardText.RetiredPackage;
                var stLbl = new Label(status) { enableRichText = false }; stLbl.AddToClassList("ze-dash-ctx-tech");
                foot.Add(stLbl);

                if (_packageOperation == null)
                {
                    if (v.Installed == null && v.InstallPlan != null)
                        foot.Add(ZeTheme.CreateButton(v.Known.AutomaticallyConnects ? DashboardText.InstallAndConnect : DashboardText.InstallWithoutWorkspaceEntry, () => BeginInstallPackage(v), ZeButtonVariant.Primary, small: true));
                    else if (v.Installed != null && v.CanRemove)
                        foot.Add(ZeTheme.CreateButton(DashboardText.Uninstall, () => BeginRemovePackage(v), ZeButtonVariant.Danger, small: true));
                }
                row.Add(foot);
                card.Add(row);
            }
            _systemScrollView.Add(card);
        }

        private static void AddKpi(VisualElement host, string text)
        { var l = new Label(text) { enableRichText = false }; l.AddToClassList("ze-dash-kpi"); host.Add(l); }

        private SystemPackageView[] BuildSystemPackageViews(DashboardCatalog catalog)
        {
            var installed = catalog.InstalledPackages.Where(p => p != null).ToArray();
            var byName = installed.ToDictionary(p => p.Name, StringComparer.Ordinal);
            if (!byName.TryGetValue("com.zerogamestudio.zeroengine.authoring", out var dashPkg))
                byName.TryGetValue("com.zerogamestudio.zeroengine.dashboard", out dashPkg);
            string dashPkgId = dashPkg?.PackageId ?? string.Empty;
            var result = new List<SystemPackageView>();

            foreach (var known in DashboardPackageCatalog.KnownPackages)
            {
                byName.TryGetValue(known.Name, out var inst);
                var mod = catalog.Modules.FirstOrDefault(m => m.Source.Kind == DashboardSourceKind.Package && m.Source.PackageName == known.Name);
                bool hasErr = inst != null && catalog.Diagnostics.Any(d => IsBelow(d.SourcePath, inst.ResolvedPath));
                DashboardPackageInstallPlan plan = null; string instReason = string.Empty, remReason = string.Empty; bool canRem = false;
                if (inst == null) DashboardPackageCatalog.TryCreateInstallPlan(dashPkgId, known.Name, installed, out plan, out instReason);
                else canRem = DashboardPackageCatalog.CanRemove(inst, installed, out remReason);
                result.Add(new SystemPackageView(known, inst, mod, hasErr, plan, instReason, canRem, remReason));
            }

            foreach (var pkg in installed.Where(p => ShouldShowInstalledPackage(p) && !DashboardPackageCatalog.TryGet(p.Name, out _)).OrderBy(p => p.DisplayName, StringComparer.Ordinal))
            {
                var mod = catalog.Modules.FirstOrDefault(m => m.Source.Kind == DashboardSourceKind.Package && m.Source.PackageName == pkg.Name);
                result.Add(new SystemPackageView(null, pkg, mod, catalog.Diagnostics.Any(d => IsBelow(d.SourcePath, pkg.ResolvedPath)), null, DashboardText.ExternalPackageActionUnavailable, false, DashboardText.ExternalPackageActionUnavailable));
            }
            return result.ToArray();
        }

        private bool ShouldShowInstalledPackage(DashboardInstalledPackage p) =>
            p.Name.StartsWith("com.zerogamestudio.zeroengine", StringComparison.Ordinal) ||
            p.Name == "com.zerogamestudio.analytics" ||
            _catalog.Modules.Any(m => m.Source.Kind == DashboardSourceKind.Package && m.Source.PackageName == p.Name) ||
            _catalog.Diagnostics.Any(d => IsBelow(d.SourcePath, p.ResolvedPath));

        private void BeginInstallPackage(SystemPackageView v)
        {
            if (v.InstallPlan == null || !EditorUtility.DisplayDialog(DashboardText.InstallPackageTitle, DashboardText.ConfirmInstallPackage(v.DisplayName, v.InstallPlan.PackageUrls.Count, v.Known.AutomaticallyConnects), DashboardText.Install, DashboardText.Cancel)) return;
            BeginPackageOperation(DashboardText.InstallPackageOperation(v.DisplayName), v.InstallPlan.PackageUrls.ToArray(), Array.Empty<string>());
        }

        private void BeginRemovePackage(SystemPackageView v)
        {
            if (v.Installed == null || !v.CanRemove || !EditorUtility.DisplayDialog(DashboardText.UninstallPackageTitle, DashboardText.ConfirmUninstallPackage(v.DisplayName), DashboardText.Uninstall, DashboardText.Cancel)) return;
            BeginPackageOperation(DashboardText.UninstallPackageOperation(v.DisplayName), Array.Empty<string>(), new[] { v.Installed.Name });
        }

        private void BeginPackageOperation(string label, string[] add, string[] remove)
        {
            try { _packageOperation = Client.AddAndRemove(add, remove); _packageOperationLabel = label; _packageOperationMessage = string.Empty; }
            catch (Exception ex) { _packageOperation = null; _packageOperationLabel = string.Empty; _packageOperationMessage = DashboardText.PackageOperationFailed(label, ex.Message); _packageOperationMessageType = MessageType.Error; }
            _systemPageRenderedKey = string.Empty;
            if (_page == 1) RebuildSystemPageIfDirty();
        }

        private void PollPackageOperation()
        {
            if (_packageOperation == null || !_packageOperation.IsCompleted) return;
            var req = _packageOperation; string label = _packageOperationLabel;
            _packageOperation = null; _packageOperationLabel = string.Empty;
            if (req.Error == null) { _packageOperationMessage = DashboardText.PackageOperationSucceeded(label); _packageOperationMessageType = MessageType.Info; InvalidateAndQueueCatalogRefresh(); }
            else { _packageOperationMessage = DashboardText.PackageOperationFailed(label, req.Error.message); _packageOperationMessageType = MessageType.Error; }
            _systemPageRenderedKey = string.Empty;
            if (_page == 1) RebuildSystemPageIfDirty();
        }

        private sealed class SystemPackageView
        {
            internal SystemPackageView(DashboardKnownPackage known, DashboardInstalledPackage inst, DashboardModule mod, bool err, DashboardPackageInstallPlan plan, string instReason, bool canRem, string remReason)
            {
                Known = known; Installed = inst; Module = mod; HasDescriptorError = err; InstallPlan = plan;
                InstallUnavailableReason = instReason ?? string.Empty; CanRemove = canRem; RemoveUnavailableReason = remReason ?? string.Empty;
                ToolCount = mod?.VisibleActions.Count ?? 0; PanelCount = mod?.Panels.Count ?? 0; ReferenceCount = mod?.VisibleReferences.Count ?? 0;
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
