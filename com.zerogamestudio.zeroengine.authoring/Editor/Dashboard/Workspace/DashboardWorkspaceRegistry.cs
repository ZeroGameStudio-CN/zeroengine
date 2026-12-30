using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor.Dashboard
{
    internal sealed class DashboardWorkspaceRegistry
    {
        private readonly IReadOnlyDictionary<string, Type> _providers;
        private DashboardWorkspaceRegistry(IReadOnlyDictionary<string, Type> providers, IReadOnlyList<DashboardDiagnostic> diagnostics) { _providers = providers; Diagnostics = diagnostics; }
        internal IReadOnlyList<DashboardDiagnostic> Diagnostics { get; }
        internal static DashboardWorkspaceRegistry Build(DashboardCatalog catalog) => Build(catalog, TypeCache.GetTypesDerivedFrom<IEditorWorkspacePanelProvider>());

        internal static DashboardWorkspaceRegistry Build(DashboardCatalog catalog, IEnumerable<Type> providerTypes)
        {
            var diagnostics = new List<DashboardDiagnostic>();
            var candidates = (providerTypes ?? Array.Empty<Type>())
                .Where(t => t != null && !t.IsAbstract && !t.IsInterface && typeof(IEditorWorkspacePanelProvider).IsAssignableFrom(t))
                .OrderBy(t => t.AssemblyQualifiedName, StringComparer.Ordinal)
                .Select(t => (Attr: (EditorWorkspacePanelProviderAttribute)Attribute.GetCustomAttribute(t, typeof(EditorWorkspacePanelProviderAttribute), false), Type: t))
                .Where(x => x.Attr != null && !string.IsNullOrWhiteSpace(x.Attr.ProviderId))
                .Select(x => new KeyValuePair<string, Type>(x.Attr.ProviderId.Trim(), x.Type)).ToArray();

            var providers = new Dictionary<string, Type>(StringComparer.Ordinal);
            var allPanels = catalog.Modules.SelectMany(m => m.Panels).ToArray();
            foreach (var grp in candidates.GroupBy(x => x.Key, StringComparer.Ordinal))
            {
                var matches = grp.ToArray();
                if (matches.Length == 1) { providers[grp.Key] = matches[0].Value; continue; }
                foreach (var p in allPanels.Where(p => string.Equals(p.ProviderId, grp.Key, StringComparison.Ordinal)))
                    diagnostics.Add(PanelError("workspace-provider-duplicate", $"Workspace provider ID '{grp.Key}' is declared by multiple types; the panel is hidden.", p));
            }
            foreach (var p in allPanels)
                if (!providers.ContainsKey(p.ProviderId) && !diagnostics.Any(d => d.EntryId == p.Id && d.ModuleId == p.ModuleId))
                    diagnostics.Add(PanelError("workspace-provider-missing", $"Workspace provider '{p.ProviderId}' is not available; the panel is hidden.", p));
            return new(providers, diagnostics);
        }

        internal bool IsAvailable(DashboardPanel panel) => panel != null && _providers.ContainsKey(panel.ProviderId);

        internal bool TryCreate(DashboardPanel d, out IEditorWorkspacePanel panel, out DashboardDiagnostic diagnostic)
        {
            panel = null; diagnostic = null;
            if (d == null || !_providers.TryGetValue(d.ProviderId, out Type type)) { diagnostic = PanelError("workspace-provider-missing", "Workspace provider is unavailable.", d); return false; }
            try
            {
                panel = ((IEditorWorkspacePanelProvider)Activator.CreateInstance(type)).CreatePanel(d.Id);
                if (panel != null) return true;
                diagnostic = PanelError("workspace-panel-not-created", $"Provider '{d.ProviderId}' did not create panel '{d.Id}'.", d);
                return false;
            }
            catch (Exception ex) { diagnostic = PanelError("workspace-provider-failed", ex.GetBaseException().Message, d); return false; }
        }

        private static DashboardDiagnostic PanelError(string code, string message, DashboardPanel p) =>
            new(DashboardDiagnosticSeverity.Error, code, message, p?.SourcePath ?? string.Empty, p?.ModuleId, p?.Id);
    }
}
