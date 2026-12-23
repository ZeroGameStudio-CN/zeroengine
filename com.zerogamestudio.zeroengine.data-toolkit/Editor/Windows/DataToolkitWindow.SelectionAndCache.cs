using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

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
            EnsureContext();
            session.SelectType(type);
            SyncCompatFieldsFromSession();
        }

        internal bool TrySelectWorkspaceType(string typeId)
        {
            EnsureContext();
            if (string.IsNullOrWhiteSpace(typeId))
                return false;

            var type = typesToDisplay.FirstOrDefault(item =>
                string.Equals(item.AssemblyQualifiedName, typeId, StringComparison.Ordinal));
            if (type == null)
                return false;

            bool ok = session.TryApplyRoute(typeId);
            SyncCompatFieldsFromSession();
            repaintRequested?.Invoke();
            return ok;
        }

        internal bool TryApplyWorkspaceRoute(string subrouteId)
        {
            var status = TryApplyWorkspaceRouteWithStatus(subrouteId);
            return status == DataToolkitNavigationStatus.Resolved ||
                   status == DataToolkitNavigationStatus.Accepted;
        }

        internal DataToolkitNavigationStatus TryApplyWorkspaceRouteWithStatus(string subrouteId)
        {
            EnsureContext();
            var status = session.TryApplyRouteWithStatus(subrouteId);
            SyncCompatFieldsFromSession();
            repaintRequested?.Invoke();
            return status;
        }

        private bool SelectAssetByPath(string assetPath)
        {
            EnsureContext();
            bool selected = session.SelectAssetByPath(assetPath);
            SyncCompatFieldsFromSession();
            return selected;
        }

        private void SelectAsset(UnityEngine.Object asset)
        {
            if (asset == null)
            {
                ClearSelectedAsset();
                return;
            }

            string path = AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrEmpty(path))
                SelectAssetByPath(path);
        }

        private void ClearSelectedAsset()
        {
            EnsureContext();
            session.ClearSelectedAsset();
            SyncCompatFieldsFromSession();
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
            EnsureContext();
            return session.BuildSummaryText();
        }

        private string GetAssetCountLabel(Type type)
        {
            if (type == null)
                return string.Empty;
            EnsureContext();
            int count = session.Index.GetAssetCount(type, computeIfMissing: type == selectedType);
            return count >= 0 ? count.ToString() : "...";
        }

        private void RefreshCaches()
        {
            EnsureContext();
            session.RefreshCaches();
            SyncCompatFieldsFromSession();
            RequestRepaint();
        }

        private void SavePersistentState()
        {
            if (session == null)
                return;
            SyncCompatScrollFieldsToSession();
            session.SaveState();
        }
    }
}
