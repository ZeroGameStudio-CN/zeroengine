using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;
using Object = UnityEngine.Object;

namespace ZeroEngine.Favorites.Editor
{
    public static class DataToolkitBridge
    {
        private const string ToolkitNamespace = "ZGS.DataToolkit.Editor.";
        private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // The optional static registry and discovery classes share the window's editor assembly.
        private static readonly Type WindowType = TypeCache.GetTypesDerivedFrom<EditorWindow>()
            .FirstOrDefault(type => type.FullName == ToolkitNamespace + "DataToolkitWindow");

        private static readonly Dictionary<Type, bool> AttributedTypes = new();
        private static readonly HashSet<Type> DiscoveredTypes = new();
        private static double _nextDiscovery;
        private static Func<Object, IEditorWorkspaceRouteNavigator, bool> _typedNavigator;

        public static void RegisterTypedNavigator(Func<Object, IEditorWorkspaceRouteNavigator, bool> navigator)
        {
            _typedNavigator = navigator;
        }

        public static bool CanOpenInDataToolkit(Object asset)
        {
            // Verify Toolkit availability and main-asset identity first: SelectAssetByPath routes by
            // (type, assetPath) and cannot disambiguate same-type ScriptableObject sub-assets.
            if (WindowType == null || asset == null || !(asset is ScriptableObject) || !AssetDatabase.IsMainAsset(asset))
                return false;

            try
            {
                Type type = asset.GetType();
                if (!AttributedTypes.TryGetValue(type, out bool attributed))
                {
                    attributed = type.CustomAttributes.Any(attribute =>
                        attribute.AttributeType.Name == "ManageableDataAttribute");
                    AttributedTypes[type] = attributed;
                }
                if (attributed)
                    return true;

                // A project profile can add unannotated types. Avoid recreating it for every row on repaint.
                double now = EditorApplication.timeSinceStartup;
                if (now >= _nextDiscovery)
                {
                    _nextDiscovery = now + 1;
                    RefreshDiscoveredTypes();
                }
                return DiscoveredTypes.Contains(type);
            }
            catch (Exception exception)
            {
                RethrowIfExitGui(exception);
                // Optional packages and their project adapters can be absent or version-incompatible.
                return false;
            }
        }

        private static void RefreshDiscoveredTypes()
        {
            DiscoveredTypes.Clear();
            var discovery = WindowType.Assembly.GetType(ToolkitNamespace + "ManageableDataTypeDiscovery");
            if (discovery == null)
                return;

            object profile = CreateDefaultProfile();
            object settings = profile?.GetType().GetProperty("Settings")?.GetValue(profile);
            var method = settings == null ? null :
                discovery.GetMethod("GetManageableScriptableObjectTypes", new[] { settings.GetType() });
            object result = method != null
                ? method.Invoke(null, new[] { settings })
                : discovery.GetMethod("GetManageableScriptableObjectTypes", Type.EmptyTypes)?.Invoke(null, null);
            if (result is IEnumerable<Type> types)
                DiscoveredTypes.UnionWith(types);
        }

        private static object CreateDefaultProfile()
        {
            return WindowType.Assembly.GetType(ToolkitNamespace + "DataToolkitProjectRegistry")
                ?.GetMethod("CreateDefaultProfile", Type.EmptyTypes)?.Invoke(null, null);
        }

        public static bool TryOpenInDataToolkit(Object asset, IEditorWorkspaceRouteNavigator routeNavigator = null)
        {
            if (!CanOpenInDataToolkit(asset))
                return false;

            if (_typedNavigator != null)
            {
                // When the typed V3 navigator is registered, honor its explicit acceptance or rejection
                // directly without falling back to legacy reflection (which could bypass scope guards),
                // while always propagating ExitGUIException control flow.
                try
                {
                    return _typedNavigator(asset, routeNavigator);
                }
                catch (Exception exception)
                {
                    RethrowIfExitGui(exception);
                    return false;
                }
            }

            if (WindowType == null)
                return false;

            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path))
                return false;
            string typeId = asset.GetType().AssemblyQualifiedName;
            if (routeNavigator != null && TryOpenWorkspace(routeNavigator, typeId, path))
                return true;

            try
            {
                var profile = CreateDefaultProfile();
                if (profile == null)
                    return false;
                var open = WindowType.GetMethod("Open", new[] { profile.GetType() });
                var window = open?.Invoke(null, new[] { profile });
                return window != null &&
                       InvokeSelection(window, "TrySelectWorkspaceType", typeId) &&
                       InvokeSelection(window, "SelectAssetByPath", path);
            }
            catch (Exception exception)
            {
                RethrowIfExitGui(exception);
                return false;
            }
        }

        private static bool TryOpenWorkspace(IEditorWorkspaceRouteNavigator navigator, string typeId, string path)
        {
            try
            {
                bool routed =
                    navigator.TryShowWorkspace(new EditorWorkspaceRoute("com.zerogamestudio.zeroengine.data-toolkit", "data-manager", typeId)) ||
                    navigator.TryShowWorkspace(new EditorWorkspaceRoute("data-toolkit", "data-manager", typeId));
                if (!routed)
                    return false;

                // The hosted panel applies the type route itself. Only target an unambiguous embedded view.
                var embedded = WindowType.GetField("embeddedHost", InstanceMembers);
                Object view = null;
                foreach (var candidate in Resources.FindObjectsOfTypeAll(WindowType))
                {
                    if (!(embedded?.GetValue(candidate) is true))
                        continue;
                    if (view != null)
                        return false;
                    view = candidate;
                }
                return view != null && InvokeSelection(view, "SelectAssetByPath", path);
            }
            catch (Exception exception)
            {
                RethrowIfExitGui(exception);
                return false;
            }
        }

        private static void RethrowIfExitGui(Exception exception)
        {
            for (Exception cursor = exception; cursor != null; cursor = cursor.InnerException)
            {
                if (cursor is ExitGUIException)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cursor).Throw();
            }
        }

        private static bool InvokeSelection(object window, string methodName, string value)
        {
            var method = WindowType.GetMethod(methodName, InstanceMembers, null, new[] { typeof(string) }, null);
            if (method == null)
                return false;
            return !(method.Invoke(window, new object[] { value }) is false);
        }
    }
}
