using System;
using System.Collections.Generic;
using ZeroEngine.EditorUI;

namespace ZGS.DataToolkit.Editor
{
    public enum DataToolkitCommandSlot
    {
        HeaderPrimary = 0,
        HeaderSecondary = 1,
        Overflow = 2,
        InspectorHeader = 3
    }

    public sealed class DataToolkitCommand
    {
        public DataToolkitCommand(
            string id,
            EditorWorkspaceAction action,
            DataToolkitCommandSlot slot = DataToolkitCommandSlot.HeaderSecondary,
            int order = 0)
        {
            Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id.Trim();
            Action = action ?? throw new ArgumentNullException(nameof(action));
            Slot = slot;
            Order = order;
        }

        public string Id { get; }
        public EditorWorkspaceAction Action { get; }
        public DataToolkitCommandSlot Slot { get; }
        public int Order { get; }
    }

    /// <summary>
    /// Declarative command provider for Data Manager 3.0 UI Toolkit chrome.
    /// Providers that also implement legacy IMGUI <see cref="IDataToolkitHeaderActionProvider"/>
    /// or <see cref="IDataToolkitToolbarProvider"/> are automatically deduplicated in UITK hosts.
    /// </summary>
    public interface IDataToolkitCommandProvider
    {
        int Order { get; }
        IEnumerable<DataToolkitCommand> GetCommands(DataToolkitContext context);
    }
}
