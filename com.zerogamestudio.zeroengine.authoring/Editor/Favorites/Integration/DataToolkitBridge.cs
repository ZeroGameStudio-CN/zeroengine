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

        private static readonly Type WindowType = TypeCache.GetTypesDerivedFrom<EditorWindow>()
            .FirstOrDefault(t => t.FullName == ToolkitNamespace + "DataToolkitWindow");
        private static readonly Dictionary<Type, bool> AttributedTypes = new();
        private static readonly HashSet<Type> DiscoveredTypes = new();
        private static double _nextDiscovery;
        private static Func<Object, IEditorWorkspaceRouteNavigator, bool> _typedNavigator;

        public static void RegisterTypedNavigator(Func<Object, IEditorWorkspaceRouteNavigator, bool> navigator) =>
            _typedNavigator = navigator;

        public static bool CanOpenInDataToolkit(Object asset)
        {
            if (WindowType == null || asset is not ScriptableObject || !AssetDatabase.IsMainAsset(asset)) return false;
            try
            {
                Type type = asset.GetType();
                if (!AttributedTypes.TryGetValue(type, out bool attributed))
                    AttributedTypes[type] = attributed = type.CustomAttributes.Any(a => a.AttributeType.Name == "ManageableDataAttribute");
                if (attributed) return true;

                double now = EditorApplication.timeSinceStartup;
                if (now >= _nextDiscovery) { _nextDiscovery = now + 1; RefreshDiscoveredTypes(); }
                return DiscoveredTypes.Contains(type);
            }
            catch (Exception ex) { RethrowIfExitGui(ex); return false; }
        }

        private static void RefreshDiscoveredTypes()
        {
            DiscoveredTypes.Clear();
            var discovery = WindowType.Assembly.GetType(ToolkitNamespace + "ManageableDataTypeDiscovery");
            if (discovery == null) return;
            var profile = CreateDefaultProfile();
            object settings = profile?.GetType().GetProperty("Settings")?.GetValue(profile);
            var method = settings == null ? null : discovery.GetMethod("GetManageableScriptableObjectTypes", new[] { settings.GetType() });
            object result = method != null ? method.Invoke(null, new[] { settings }) : discovery.GetMethod("GetManageableScriptableObjectTypes", Type.EmptyTypes)?.Invoke(null, null);
            if (result is IEnumerable<Type> types) DiscoveredTypes.UnionWith(types);
        }

        private static object CreateDefaultProfile() =>
            WindowType.Assembly.GetType(ToolkitNamespace + "DataToolkitProjectRegistry")
                ?.GetMethod("CreateDefaultProfile", Type.EmptyTypes)?.Invoke(null, null);

        public static bool TryOpenInDataToolkit(Object asset, IEditorWorkspaceRouteNavigator routeNavigator = null)
        {
            if (!CanOpenInDataToolkit(asset)) return false;
            if (_typedNavigator != null)
            {
                try { return _typedNavigator(asset, routeNavigator); }
                catch (Exception ex) { RethrowIfExitGui(ex); return false; }
            }
            if (WindowType == null) return false;
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path)) return false;
            string typeId = asset.GetType().AssemblyQualifiedName;
            if (routeNavigator != null && TryOpenWorkspace(routeNavigator, typeId, path)) return true;

            try
            {
                var profile = CreateDefaultProfile();
                var window = profile == null ? null : WindowType.GetMethod("Open", new[] { profile.GetType() })?.Invoke(null, new[] { profile });
                return window != null && InvokeSelection(window, "TrySelectWorkspaceType", typeId) && InvokeSelection(window, "SelectAssetByPath", path);
            }
            catch (Exception ex) { RethrowIfExitGui(ex); return false; }
        }

        private static bool TryOpenWorkspace(IEditorWorkspaceRouteNavigator nav, string typeId, string path)
        {
            try
            {
                if (!nav.TryShowWorkspace(new EditorWorkspaceRoute("com.zerogamestudio.zeroengine.data-toolkit", "data-manager", typeId)) &&
                    !nav.TryShowWorkspace(new EditorWorkspaceRoute("data-toolkit", "data-manager", typeId)))
                    return false;

                var embedded = WindowType.GetField("embeddedHost", InstanceMembers);
                Object view = null;
                foreach (var c in Resources.FindObjectsOfTypeAll(WindowType))
                {
                    if (embedded?.GetValue(c) is not true) continue;
                    if (view != null) return false;
                    view = c;
                }
                return view != null && InvokeSelection(view, "SelectAssetByPath", path);
            }
            catch (Exception ex) { RethrowIfExitGui(ex); return false; }
        }

        private static void RethrowIfExitGui(Exception ex)
        {
            for (var c = ex; c != null; c = c.InnerException)
                if (c is ExitGUIException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(c).Throw();
        }

        private static bool InvokeSelection(object window, string methodName, string value)
        {
            var m = WindowType.GetMethod(methodName, InstanceMembers, null, new[] { typeof(string) }, null);
            return m != null && m.Invoke(window, new object[] { value }) is not false;
        }
    }
}
