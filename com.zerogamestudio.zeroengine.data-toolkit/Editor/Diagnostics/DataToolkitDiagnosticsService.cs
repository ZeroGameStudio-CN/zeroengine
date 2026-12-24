using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ZGS.DataToolkit.Editor
{
    public static class DataToolkitDiagnosticsService
    {
        public static DataToolkitDiagnosticsReport BuildReport(
            DataToolkitContext context,
            IEnumerable<IDataToolkitAssetInspectorProvider> inspectorProviders)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            var providers = (inspectorProviders ?? Array.Empty<IDataToolkitAssetInspectorProvider>())
                .Where(provider => provider != null)
                .OrderBy(provider => provider.Order)
                .ToArray();
            var rows = new List<DataToolkitTypeCoverageInfo>();

            foreach (var type in ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(context.Settings))
            {
                rows.Add(EvaluateType(context, providers, type));
            }

            return new DataToolkitDiagnosticsReport(context.Settings.ProjectId, rows);
        }

        internal static DataToolkitTypeCoverageInfo EvaluateType(
            DataToolkitContext context,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> orderedProviders,
            Type type)
        {
            var assetPaths = AssetDiscoveryService.GetAssetPathsForType(type, context.Settings);
            var samplePath = assetPaths.FirstOrDefault();
            var sampleAsset = AssetDiscoveryService.LoadFirstAssetOfType(samplePath, type);
            var resolution = DataToolkitInspectorResolver.ResolveForDiagnostics(
                context,
                orderedProviders,
                assetPaths.Length,
                sampleAsset,
                samplePath);

            return new DataToolkitTypeCoverageInfo(
                type,
                assetPaths.Length,
                samplePath,
                resolution.CoverageLevel,
                resolution.Reason);
        }
    }
}
