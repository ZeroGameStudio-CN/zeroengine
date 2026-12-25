using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    public enum DataToolkitNavigationStatus
    {
        Accepted = 0,
        Resolved = 1,
        Failed = 2,
        Cancelled = 3
    }

    public readonly struct DataToolkitRouteTarget
    {
        public DataToolkitRouteTarget(string typeId, string assetGuid, bool isVersionedRoute)
        {
            TypeId = typeId ?? string.Empty;
            AssetGuid = assetGuid ?? string.Empty;
            IsVersionedRoute = isVersionedRoute;
        }

        public string TypeId { get; }
        public string AssetGuid { get; }
        public bool IsVersionedRoute { get; }
        public bool IsValid => !string.IsNullOrEmpty(TypeId) || !string.IsNullOrEmpty(AssetGuid);
    }

    /// <summary>
    /// Versioned cold-start-safe routing helper for Data Manager (<c>dt1/&lt;guid&gt;/&lt;escaped-type&gt;</c>).
    /// Maintains full backward compatibility with legacy raw AssemblyQualifiedName subroutes.
    /// </summary>
    public static class DataToolkitNavigation
    {
        public const string RouteVersionPrefix = "dt1/";

        private static readonly List<(string ModuleId, string PanelId)> RegisteredWorkspaceRoutes = new()
        {
            ("com.zerogamestudio.zeroengine.authoring", "data-manager"),
            ("com.zerogamestudio.zeroengine.data-toolkit", "data-manager"),
            ("data-toolkit", "data-manager")
        };

        public static void RegisterWorkspaceRoute(string moduleId, string panelId)
        {
            if (string.IsNullOrWhiteSpace(moduleId) || string.IsNullOrWhiteSpace(panelId))
                return;

            string normalizedModule = moduleId.Trim();
            string normalizedPanel = panelId.Trim();
            for (int i = 0; i < RegisteredWorkspaceRoutes.Count; i++)
            {
                if (string.Equals(RegisteredWorkspaceRoutes[i].ModuleId, normalizedModule, StringComparison.Ordinal) &&
                    string.Equals(RegisteredWorkspaceRoutes[i].PanelId, normalizedPanel, StringComparison.Ordinal))
                {
                    return;
                }
            }

            // Project-registered panel routes take precedence over generic fallback IDs.
            RegisteredWorkspaceRoutes.Insert(0, (normalizedModule, normalizedPanel));
        }

        internal static (string ModuleId, string PanelId)[] SnapshotWorkspaceRoutesForTests()
        {
            return RegisteredWorkspaceRoutes.ToArray();
        }

        internal static void RestoreWorkspaceRoutesForTests((string ModuleId, string PanelId)[] snapshot)
        {
            RegisteredWorkspaceRoutes.Clear();
            if (snapshot == null || snapshot.Length == 0)
            {
                RegisteredWorkspaceRoutes.Add(("com.zerogamestudio.zeroengine.authoring", "data-manager"));
                RegisteredWorkspaceRoutes.Add(("com.zerogamestudio.zeroengine.data-toolkit", "data-manager"));
                RegisteredWorkspaceRoutes.Add(("data-toolkit", "data-manager"));
                return;
            }

            RegisteredWorkspaceRoutes.AddRange(snapshot);
        }

        public static string FormatAssetRoute(string assetGuid, Type assetType)
        {
            string guid = (assetGuid ?? string.Empty).Trim();
            string typeId = assetType?.AssemblyQualifiedName ?? string.Empty;
            if (string.IsNullOrEmpty(guid))
                return typeId;

            string escapedType = string.IsNullOrEmpty(typeId)
                ? string.Empty
                : Uri.EscapeDataString(typeId);
            return RouteVersionPrefix + Uri.EscapeDataString(guid) + "/" + escapedType;
        }

        public static bool TryParseRoute(string subrouteId, out DataToolkitRouteTarget target)
        {
            target = default;
            if (string.IsNullOrWhiteSpace(subrouteId))
                return false;

            string trimmed = subrouteId.Trim();
            if (trimmed.StartsWith(RouteVersionPrefix, StringComparison.Ordinal))
            {
                string payload = trimmed.Substring(RouteVersionPrefix.Length);
                int slashIndex = payload.IndexOf('/');
                string rawGuid = slashIndex >= 0 ? payload.Substring(0, slashIndex) : payload;
                string rawType = slashIndex >= 0 && slashIndex + 1 < payload.Length
                    ? payload.Substring(slashIndex + 1)
                    : string.Empty;

                string guid = SafeUnescape(rawGuid).Trim();
                string typeId = SafeUnescape(rawType).Trim();
                target = new DataToolkitRouteTarget(typeId, guid, isVersionedRoute: true);
                return target.IsValid;
            }

            target = new DataToolkitRouteTarget(trimmed, string.Empty, isVersionedRoute: false);
            return true;
        }

        public static DataToolkitNavigationStatus TryOpenAsset(
            Object asset,
            IEditorWorkspaceRouteNavigator routeNavigator = null,
            EditorWorkspaceRouteSource source = null)
        {
            if (asset == null || !(asset is ScriptableObject) || !AssetDatabase.IsMainAsset(asset))
                return DataToolkitNavigationStatus.Failed;

            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path))
                return DataToolkitNavigationStatus.Failed;

            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
                return DataToolkitNavigationStatus.Failed;

            string subroute = FormatAssetRoute(guid, asset.GetType());
            if (routeNavigator != null)
            {
                for (int i = 0; i < RegisteredWorkspaceRoutes.Count; i++)
                {
                    var (moduleId, panelId) = RegisteredWorkspaceRoutes[i];
                    var route = new EditorWorkspaceRoute(moduleId, panelId, subroute, source);
                    if (routeNavigator.TryShowWorkspace(route))
                        return DataToolkitNavigationStatus.Accepted;
                }
            }

            if (!DataToolkitProjectRegistry.TryCreateDefaultProfileForNavigation(out var profile) || profile == null)
                return DataToolkitNavigationStatus.Failed;
            var window = DataToolkitWindow.Open(profile);
            if (window == null)
                return DataToolkitNavigationStatus.Failed;

            return window.TryApplyWorkspaceRouteWithStatus(subroute);
        }

        private static string SafeUnescape(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;
            try
            {
                return Uri.UnescapeDataString(value);
            }
            catch (UriFormatException)
            {
                return value;
            }
        }
    }
}
