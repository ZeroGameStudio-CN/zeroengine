using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZGS.DataToolkit.Editor
{
    public sealed partial class DataToolkitWindow
    {
        private void EnsureSelectedType()
        {
            if (selectedType != null || typesToDisplay.Length == 0)
            {
                return;
            }

            SelectType(typesToDisplay[0]);
        }

        private void SelectType(Type type)
        {
            selectedType = type;
            assetColumnScroll = Vector2.zero;
            assetSearch = string.Empty;
            ClearSelectedAsset();
            SavePersistentState();
        }

        internal bool TrySelectWorkspaceType(string typeId)
        {
            var type = typesToDisplay.FirstOrDefault(item =>
                string.Equals(item.AssemblyQualifiedName, typeId, StringComparison.Ordinal));
            if (type == null)
                return false;

            if (!IsTypeVisible(type))
                typeSearch = string.Empty;
            if (selectedType != type)
                SelectType(type);
            else
                SavePersistentState();
            repaintRequested?.Invoke();
            return true;
        }

        private void SelectAssetByPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                ClearSelectedAsset();
                return;
            }

            if (selectedAssetPath == assetPath && selectedAsset != null)
            {
                return;
            }

            selectedAssetPath = assetPath;
            SelectAsset(AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath));
            SavePersistentState();
        }

        private void SelectAsset(UnityEngine.Object asset)
        {
            if (asset == null)
            {
                ClearSelectedAsset();
                return;
            }

            if (selectedAsset == asset)
            {
                return;
            }

            selectedAsset = asset;
            Selection.activeObject = asset;
            inspectorScroll = Vector2.zero;
            allowFullInspectorForSelectedAsset = false;
            inspector.SetTarget(null);
            safeInspector.SetTarget(null, null);
            lazyPreviewInspector.SetTarget(null);
            SavePersistentState();
        }

        private void ClearSelectedAsset()
        {
            selectedAssetPath = null;
            selectedAsset = null;
            Selection.activeObject = null;
            inspectorScroll = Vector2.zero;
            allowFullInspectorForSelectedAsset = false;
            inspector.SetTarget(null);
            safeInspector.SetTarget(null, null);
            lazyPreviewInspector.SetTarget(null);
            SavePersistentState();
        }

        private void DisableProvider<TProvider>(
            TProvider provider,
            HashSet<TProvider> disabledProviders,
            string phase,
            Exception exception)
        {
            if (provider == null)
            {
                return;
            }

            disabledProviders.Add(provider);

            var key = $"{provider.GetType().FullName}|{phase}";
            if (!loggedProviderExceptionKeys.Add(key))
            {
                return;
            }

            Debug.LogException(exception);
        }

        private bool IsTypeVisible(Type type)
        {
            return string.IsNullOrWhiteSpace(typeSearch) ||
                   type.Name.IndexOf(typeSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private bool IsAssetVisible(string assetPath)
        {
            return !string.IsNullOrEmpty(assetPath) &&
                   (string.IsNullOrWhiteSpace(assetSearch) ||
                    Path.GetFileNameWithoutExtension(assetPath).IndexOf(assetSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private string BuildAssetSummaryText()
        {
            var countedAssets = assetCountCache.Values.Sum();
            var suffix = assetCountCache.Count < typesToDisplay.Length ? "+" : string.Empty;
            return string.Format(
                context.Settings.UiText.AssetSummaryFormat,
                typesToDisplay.Length,
                countedAssets,
                suffix);
        }

        private string GetAssetCountLabel(Type type)
        {
            if (type == null)
            {
                return string.Empty;
            }

            if (type == selectedType)
            {
                return CountAssetsForType(type).ToString();
            }

            return assetCountCache.TryGetValue(type, out var count) ? count.ToString() : "...";
        }

        private void RefreshCaches()
        {
            var selectionSnapshot = CaptureSelectionSnapshot();

            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
            assetCountCache.Clear();
            pendingCountTypes.Clear();
            typesToDisplay = ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(context.Settings).ToArray();
            RestoreSelectionAfterRefresh(selectionSnapshot);
            SavePersistentState();
            StartAssetCountWarmup();
            RequestRepaint();
        }

        private void SavePersistentState()
        {
            if (context == null)
            {
                return;
            }

            EditorPrefs.SetString(context.Settings.PrefKey(TypeSearchPrefSuffix), typeSearch ?? string.Empty);
            EditorPrefs.SetString(context.Settings.PrefKey(AssetSearchPrefSuffix), assetSearch ?? string.Empty);
            SaveScroll(context.Settings, TypeScrollXPrefSuffix, TypeScrollYPrefSuffix, typeColumnScroll);
            SaveScroll(context.Settings, AssetScrollXPrefSuffix, AssetScrollYPrefSuffix, assetColumnScroll);
            SaveScroll(context.Settings, InspectorScrollXPrefSuffix, InspectorScrollYPrefSuffix, inspectorScroll);
            EditorPrefs.SetFloat(context.Settings.PrefKey(BodyScrollXPrefSuffix), bodyHorizontalScroll.x);

            if (selectedType == null)
            {
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedTypePrefSuffix));
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix));
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetPathPrefSuffix));
                return;
            }

            EditorPrefs.SetString(context.Settings.PrefKey(SelectedTypePrefSuffix), selectedType.AssemblyQualifiedName);

            var assetPath = selectedAssetPath;
            if (string.IsNullOrEmpty(assetPath) && selectedAsset != null)
            {
                assetPath = AssetDatabase.GetAssetPath(selectedAsset);
            }

            if (string.IsNullOrEmpty(assetPath))
            {
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix));
                EditorPrefs.DeleteKey(context.Settings.PrefKey(SelectedAssetPathPrefSuffix));
                return;
            }

            EditorPrefs.SetString(context.Settings.PrefKey(SelectedAssetPathPrefSuffix), assetPath);
            EditorPrefs.SetString(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix), AssetDatabase.AssetPathToGUID(assetPath));
        }

        private static Vector2 LoadScroll(DataToolkitProjectSettings settings, string xSuffix, string ySuffix)
        {
            return new Vector2(
                EditorPrefs.GetFloat(settings.PrefKey(xSuffix), 0f),
                EditorPrefs.GetFloat(settings.PrefKey(ySuffix), 0f));
        }

        private static void SaveScroll(
            DataToolkitProjectSettings settings,
            string xSuffix,
            string ySuffix,
            Vector2 value)
        {
            EditorPrefs.SetFloat(settings.PrefKey(xSuffix), value.x);
            EditorPrefs.SetFloat(settings.PrefKey(ySuffix), value.y);
        }

        private bool RestorePersistedSelection()
        {
            if (context == null)
            {
                return false;
            }

            var selectedTypeId = EditorPrefs.GetString(context.Settings.PrefKey(SelectedTypePrefSuffix), string.Empty);
            if (string.IsNullOrEmpty(selectedTypeId))
            {
                return false;
            }

            var persistedType = typesToDisplay.FirstOrDefault(type => type.AssemblyQualifiedName == selectedTypeId);
            if (persistedType == null)
            {
                return false;
            }

            selectedType = persistedType;

            var assetPath = ResolvePersistedAssetPath();
            if (!string.IsNullOrEmpty(assetPath) && CanRestorePersistedAssetPath(assetPath))
            {
                selectedAssetPath = assetPath;
                selectedAsset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
                Selection.activeObject = selectedAsset;
            }

            return true;
        }

        private string ResolvePersistedAssetPath()
        {
            var assetGuid = EditorPrefs.GetString(context.Settings.PrefKey(SelectedAssetGuidPrefSuffix), string.Empty);
            if (!string.IsNullOrEmpty(assetGuid))
            {
                var assetPathFromGuid = AssetDatabase.GUIDToAssetPath(assetGuid);
                if (!string.IsNullOrEmpty(assetPathFromGuid))
                {
                    return assetPathFromGuid;
                }
            }

            return EditorPrefs.GetString(context.Settings.PrefKey(SelectedAssetPathPrefSuffix), string.Empty);
        }

        private bool CanRestorePersistedAssetPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || selectedType == null)
            {
                return false;
            }

            if (!IsInSearchRoots(assetPath) || IsInExcludedPaths(assetPath))
            {
                return false;
            }

            if (AssetBelongsToSelectedType(assetPath))
            {
                return true;
            }

            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                if (asset != null && selectedType.IsInstanceOfType(asset))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsInSearchRoots(string assetPath)
        {
            if (context.Settings.SearchRoots.Count == 0)
            {
                return assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                       assetPath.Equals("Assets", StringComparison.OrdinalIgnoreCase);
            }

            return context.Settings.SearchRoots.Any(root =>
                assetPath.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                assetPath.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
        }

        private bool IsInExcludedPaths(string assetPath)
        {
            return context.Settings.ExcludedPaths.Any(excluded =>
                assetPath.Equals(excluded, StringComparison.OrdinalIgnoreCase) ||
                assetPath.StartsWith(excluded + "/", StringComparison.OrdinalIgnoreCase));
        }

        private SelectionSnapshot CaptureSelectionSnapshot()
        {
            var assetPath = selectedAssetPath;
            if (string.IsNullOrEmpty(assetPath) && selectedAsset != null)
            {
                assetPath = AssetDatabase.GetAssetPath(selectedAsset);
            }

            var assetGuid = string.IsNullOrEmpty(assetPath) ? null : AssetDatabase.AssetPathToGUID(assetPath);
            return new SelectionSnapshot(selectedType, selectedType?.AssemblyQualifiedName, assetPath, assetGuid);
        }

        private void RestoreSelectionAfterRefresh(SelectionSnapshot selectionSnapshot)
        {
            var previousSelectedType = selectedType;
            selectedType = ResolveTypeAfterRefresh(selectionSnapshot);
            if (selectedType != previousSelectedType)
            {
                assetColumnScroll = Vector2.zero;
                assetSearch = string.Empty;
            }

            ClearSelectedAsset();

            if (selectedType == null)
            {
                EnsureSelectedType();
                return;
            }

            var assetPath = ResolveAssetPathAfterRefresh(selectionSnapshot);
            if (!string.IsNullOrEmpty(assetPath) && AssetBelongsToSelectedType(assetPath))
            {
                SelectAssetByPath(assetPath);
            }
        }

        private Type ResolveTypeAfterRefresh(SelectionSnapshot selectionSnapshot)
        {
            if (!string.IsNullOrEmpty(selectionSnapshot.SelectedTypeId))
            {
                return typesToDisplay.FirstOrDefault(type => type.AssemblyQualifiedName == selectionSnapshot.SelectedTypeId);
            }

            return selectionSnapshot.SelectedType != null && typesToDisplay.Contains(selectionSnapshot.SelectedType)
                ? selectionSnapshot.SelectedType
                : null;
        }

        private string ResolveAssetPathAfterRefresh(SelectionSnapshot selectionSnapshot)
        {
            if (!string.IsNullOrEmpty(selectionSnapshot.AssetGuid))
            {
                var assetPathFromGuid = AssetDatabase.GUIDToAssetPath(selectionSnapshot.AssetGuid);
                if (!string.IsNullOrEmpty(assetPathFromGuid))
                {
                    return assetPathFromGuid;
                }
            }

            return selectionSnapshot.AssetPath;
        }

        private bool AssetBelongsToSelectedType(string assetPath)
        {
            return selectedType != null &&
                   AssetDiscoveryService.GetAssetPathsForType(selectedType, context.Settings).Contains(assetPath);
        }

        private int CountAssetsForType(Type type)
        {
            if (type == null)
            {
                return 0;
            }

            if (assetCountCache.TryGetValue(type, out var count))
            {
                return count;
            }

            count = AssetDiscoveryService.GetAssetPathsForType(type, context.Settings).Length;
            assetCountCache[type] = count;
            return count;
        }

        private void StartAssetCountWarmup()
        {
            pendingCountTypes.Clear();
            foreach (var type in typesToDisplay)
            {
                if (type != null && !assetCountCache.ContainsKey(type))
                {
                    pendingCountTypes.Enqueue(type);
                }
            }

            if (pendingCountTypes.Count == 0)
            {
                StopAssetCountWarmup();
                return;
            }

            if (isWarmingAssetCounts)
            {
                return;
            }

            EditorApplication.update += WarmAssetCountsStep;
            isWarmingAssetCounts = true;
        }

        private void StopAssetCountWarmup()
        {
            if (!isWarmingAssetCounts)
            {
                return;
            }

            EditorApplication.update -= WarmAssetCountsStep;
            isWarmingAssetCounts = false;
        }

        private void WarmAssetCountsStep()
        {
            if (pendingCountTypes.Count == 0)
            {
                StopAssetCountWarmup();
                RequestRepaint();
                return;
            }

            var type = pendingCountTypes.Dequeue();
            if (type != null && !assetCountCache.ContainsKey(type))
            {
                CountAssetsForType(type);
            }

            RequestRepaint();
            if (pendingCountTypes.Count == 0)
            {
                StopAssetCountWarmup();
            }
        }
    }
}
