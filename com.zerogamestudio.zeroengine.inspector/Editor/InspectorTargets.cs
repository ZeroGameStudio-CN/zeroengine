using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    /// <summary>One script is the layout identity for assets, prefab components and scene instances.</summary>
    internal static class InspectorTargets
    {
        internal static MonoScript Script(Object target)
        {
            if (!target || target is ConfigFormLayout) return null;
            MonoScript script;
            if (target is MonoBehaviour component)
                script = MonoScript.FromMonoBehaviour(component);
            else if (target is ScriptableObject asset && AssetDatabase.IsMainAsset(asset))
            {
                string path = AssetDatabase.GetAssetPath(asset);
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)) return null;
                script = MonoScript.FromScriptableObject(asset);
            }
            else return null;

            return script && script.GetClass() == target.GetType() &&
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string _, out long _) ? script : null;
        }

        internal static bool IsProjectScript(MonoScript script) => script &&
            AssetDatabase.GetAssetPath(script).StartsWith("Assets/", StringComparison.Ordinal);

        internal static bool CanArrange(Object target)
        {
            return Script(target);
        }

        internal static bool IsAsset(ScriptableObject asset) => asset && Script(asset);
        internal static bool CanEditAsset(ScriptableObject asset) => ConfigFormPreview.IsActive && IsAsset(asset);

        internal static Object[] SelectPeers(Object source)
        {
            if (!CanArrange(source)) throw new InvalidOperationException("请选择项目配置资产或项目脚本组件。");
            if (source is MonoBehaviour) return new[] { source };
            return Selection.objects.OfType<ScriptableObject>()
                .Where(asset => asset && asset.GetType() == source.GetType() && IsAsset(asset))
                .Cast<Object>().Prepend(source).Distinct().ToArray();
        }

        internal static bool SupportsLayout(Type type) => type != null && type != typeof(ConfigFormLayout) &&
            (typeof(ScriptableObject).IsAssignableFrom(type) || typeof(MonoBehaviour).IsAssignableFrom(type));

        internal static bool CanChoose(Object selection) => selection is GameObject go
            ? go.GetComponentsInChildren<MonoBehaviour>(true).Any(CanArrange)
            : CanArrange(selection);

        internal static void Choose(Object selection, Action<Object> open)
        {
            if (selection is not GameObject go) { open(selection); return; }
            var components = go.GetComponentsInChildren<MonoBehaviour>(true).Where(CanArrange).ToArray();
            if (components.Length <= 1) { open(components.FirstOrDefault()); return; }

            var menu = new GenericMenu();
            var used = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var component in components)
            {
                var path = AnimationUtility.CalculateTransformPath(component.transform, go.transform);
                var label = (path.Length > 0 ? path + "/" : "") + component.GetType().Name;
                used.TryGetValue(label, out int count);
                used[label] = count + 1;
                menu.AddItem(new GUIContent(count > 0 ? $"{label} ({count + 1})" : label), false, () => open(component));
            }
            menu.ShowAsContext();
        }
    }
}
