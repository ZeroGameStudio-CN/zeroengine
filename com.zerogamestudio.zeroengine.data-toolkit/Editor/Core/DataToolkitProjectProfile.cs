using System;
using System.Collections.Generic;
using System.Linq;

namespace ZGS.DataToolkit.Editor
{
    public sealed class DataToolkitProjectProfile
    {
        public DataToolkitProjectProfile(
            DataToolkitProjectSettings settings,
            IEnumerable<IDataToolkitToolbarProvider> toolbarProviders = null,
            IEnumerable<IDataToolkitAssetInspectorProvider> assetInspectorProviders = null,
            IEnumerable<IDataToolkitHeaderActionProvider> headerActionProviders = null)
            : this(settings, toolbarProviders, assetInspectorProviders, headerActionProviders, commandProviders: null)
        {
        }

        public DataToolkitProjectProfile(
            DataToolkitProjectSettings settings,
            IEnumerable<IDataToolkitToolbarProvider> toolbarProviders,
            IEnumerable<IDataToolkitAssetInspectorProvider> assetInspectorProviders,
            IEnumerable<IDataToolkitHeaderActionProvider> headerActionProviders,
            IEnumerable<IDataToolkitCommandProvider> commandProviders)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            ToolbarProviders = (toolbarProviders ?? Array.Empty<IDataToolkitToolbarProvider>())
                .Where(provider => provider != null)
                .OrderBy(provider => provider.Order)
                .ToArray();
            AssetInspectorProviders = (assetInspectorProviders ?? Array.Empty<IDataToolkitAssetInspectorProvider>())
                .Where(provider => provider != null)
                .OrderBy(provider => provider.Order)
                .ToArray();
            HeaderActionProviders = (headerActionProviders ?? Array.Empty<IDataToolkitHeaderActionProvider>())
                .Where(provider => provider != null)
                .OrderBy(provider => provider.Order)
                .ToArray();

            var mergedCommands = new List<IDataToolkitCommandProvider>();
            if (commandProviders != null)
                mergedCommands.AddRange(commandProviders.Where(provider => provider != null));
            foreach (var provider in HeaderActionProviders)
            {
                if (provider is IDataToolkitCommandProvider cmd && !mergedCommands.Contains(cmd))
                    mergedCommands.Add(cmd);
            }
            foreach (var provider in ToolbarProviders)
            {
                if (provider is IDataToolkitCommandProvider cmd && !mergedCommands.Contains(cmd))
                    mergedCommands.Add(cmd);
            }

            CommandProviders = mergedCommands
                .OrderBy(provider => provider.Order)
                .ToArray();
        }

        public DataToolkitProjectSettings Settings { get; }
        public IReadOnlyList<IDataToolkitToolbarProvider> ToolbarProviders { get; }
        public IReadOnlyList<IDataToolkitAssetInspectorProvider> AssetInspectorProviders { get; }
        public IReadOnlyList<IDataToolkitHeaderActionProvider> HeaderActionProviders { get; }
        public IReadOnlyList<IDataToolkitCommandProvider> CommandProviders { get; }
    }
}
