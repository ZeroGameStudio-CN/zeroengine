using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Editor.Dashboard
{
    internal sealed class DashboardActionRegistry
    {
        private readonly IReadOnlyDictionary<string, Type> _providerTypes;
        private readonly Dictionary<string, IEditorToolActionProvider> _providers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IEditorToolAction> _actions = new(StringComparer.Ordinal);

        private DashboardActionRegistry(IReadOnlyDictionary<string, Type> providerTypes, IReadOnlyList<DashboardDiagnostic> diagnostics)
        { _providerTypes = providerTypes; Diagnostics = diagnostics; }

        internal IReadOnlyList<DashboardDiagnostic> Diagnostics { get; }

        internal static DashboardActionRegistry Build(DashboardCatalog catalog) => Build(catalog, TypeCache.GetTypesDerivedFrom<IEditorToolActionProvider>());

        internal static DashboardActionRegistry Build(DashboardCatalog catalog, IEnumerable<Type> providerTypes)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            var diagnostics = new List<DashboardDiagnostic>();
            var candidates = (providerTypes ?? Array.Empty<Type>())
                .Where(t => t != null && !t.IsAbstract && !t.IsInterface && typeof(IEditorToolActionProvider).IsAssignableFrom(t))
                .OrderBy(t => t.AssemblyQualifiedName, StringComparer.Ordinal)
                .Select(t => (Attr: (EditorToolActionProviderAttribute)Attribute.GetCustomAttribute(t, typeof(EditorToolActionProviderAttribute), false), Type: t))
                .Where(x => x.Attr != null && !string.IsNullOrWhiteSpace(x.Attr.ProviderId))
                .Select(x => (Id: x.Attr.ProviderId.Trim(), x.Type)).ToList();

            var map = new Dictionary<string, Type>(StringComparer.Ordinal);
            var dups = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in candidates.GroupBy(x => x.Id, StringComparer.Ordinal))
            {
                var arr = g.ToArray();
                if (arr.Length == 1) map[g.Key] = arr[0].Type; else dups.Add(g.Key);
            }

            foreach (var e in catalog.Modules.SelectMany(m => m.Entries).Where(e => e.ExecutionKind == DashboardEntryExecutionKind.Provider))
            {
                if (dups.Contains(e.ProviderId))
                    diagnostics.Add(EntryError("action-provider-duplicate", $"Action provider ID '{e.ProviderId}' is declared by multiple types; the action is unavailable.", e));
                else if (!map.ContainsKey(e.ProviderId))
                    diagnostics.Add(EntryError("action-provider-missing", $"Action provider '{e.ProviderId}' is not available.", e));
            }
            return new DashboardActionRegistry(map, diagnostics);
        }

        internal bool TryGetState(DashboardEntry entry, out EditorToolActionState state, out DashboardDiagnostic diagnostic)
        {
            state = null;
            if (!TryGetAction(entry, out var action, out diagnostic)) return false;
            try
            {
                state = action.GetState();
                if (state != null) return true;
                diagnostic = EntryError("action-state-missing", $"Action '{entry.ProviderId}/{entry.ActionId}' returned no state.", entry);
                return false;
            }
            catch (Exception ex) { diagnostic = EntryError("action-state-failed", ex.GetBaseException().Message, entry); return false; }
        }

        internal bool TryExecute(DashboardEntry entry, EditorToolActionContext context, out EditorToolActionResult result, out DashboardDiagnostic diagnostic)
        {
            result = null;
            if (!TryGetAction(entry, out var action, out diagnostic)) return false;
            try
            {
                result = action.Execute(context);
                if (result != null) return true;
                diagnostic = EntryError("action-result-missing", $"Action '{entry.ProviderId}/{entry.ActionId}' returned no result.", entry);
                return false;
            }
            catch (Exception ex) { diagnostic = EntryError("action-execution-failed", ex.GetBaseException().Message, entry); return false; }
        }

        private bool TryGetAction(DashboardEntry entry, out IEditorToolAction action, out DashboardDiagnostic diagnostic)
        {
            action = null; diagnostic = null;
            if (entry == null || entry.ExecutionKind != DashboardEntryExecutionKind.Provider)
            { diagnostic = EntryError("action-binding-invalid", "The entry is not bound to a provider action.", entry); return false; }

            string key = entry.ProviderId + "/" + entry.ActionId;
            if (_actions.TryGetValue(key, out action)) return true;
            if (!_providerTypes.TryGetValue(entry.ProviderId, out var providerType))
            { diagnostic = EntryError("action-provider-missing", $"Action provider '{entry.ProviderId}' is not available.", entry); return false; }

            if (!_providers.TryGetValue(entry.ProviderId, out var provider))
            {
                try { provider = _providers[entry.ProviderId] = (IEditorToolActionProvider)Activator.CreateInstance(providerType); }
                catch (Exception ex) { diagnostic = EntryError("action-provider-failed", ex.GetBaseException().Message, entry); return false; }
            }
            try
            {
                action = provider.CreateAction(entry.ActionId);
                if (action == null) { diagnostic = EntryError("action-not-created", $"Provider '{entry.ProviderId}' did not create action '{entry.ActionId}'.", entry); return false; }
                _actions[key] = action;
                return true;
            }
            catch (Exception ex) { diagnostic = EntryError("action-creation-failed", ex.GetBaseException().Message, entry); return false; }
        }

        private static DashboardDiagnostic EntryError(string code, string msg, DashboardEntry e) =>
            new(DashboardDiagnosticSeverity.Error, code, msg, e?.SourcePath ?? string.Empty, e?.ModuleId, e?.Id, e?.MenuPath);
    }
}
