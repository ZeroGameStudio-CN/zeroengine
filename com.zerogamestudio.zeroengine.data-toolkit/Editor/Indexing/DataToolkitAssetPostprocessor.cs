using System;
using UnityEditor;

namespace ZGS.DataToolkit.Editor
{
    internal sealed class DataToolkitAssetPostprocessor : AssetPostprocessor
    {
        internal static event Action<string[], string[], string[], string[]> AssetsChanged;

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if ((importedAssets == null || importedAssets.Length == 0) &&
                (deletedAssets == null || deletedAssets.Length == 0) &&
                (movedAssets == null || movedAssets.Length == 0) &&
                (movedFromAssetPaths == null || movedFromAssetPaths.Length == 0))
            {
                return;
            }

            if (HasAnyPotentialScriptableObjectPath(importedAssets) ||
                HasAnyPotentialScriptableObjectPath(deletedAssets) ||
                HasAnyPotentialScriptableObjectPath(movedAssets) ||
                HasAnyPotentialScriptableObjectPath(movedFromAssetPaths))
            {
                AssetDiscoveryService.ClearCaches();
            }

            AssetsChanged?.Invoke(
                importedAssets ?? Array.Empty<string>(),
                deletedAssets ?? Array.Empty<string>(),
                movedAssets ?? Array.Empty<string>(),
                movedFromAssetPaths ?? Array.Empty<string>());
        }

        private static bool HasAnyPotentialScriptableObjectPath(string[] paths)
        {
            if (paths == null)
                return false;
            for (int i = 0; i < paths.Length; i++)
            {
                if (DataToolkitAssetIndex.IsPotentialScriptableObjectPath(paths[i]))
                    return true;
            }
            return false;
        }
    }
}
