using System.IO;
using UnityEditor;
using UnityEngine;
using ZeroEngine.UI.Toast;

namespace ZeroEngine.UI.Editor.Toast
{
    public static class ToastInstaller
    {
        private const string InstallRoot = "Assets/ZeroEngineGenerated/Toast";
        private const string SettingsPath = InstallRoot + "/ToastSettings.asset";
        private const string ItemPrefabPath = InstallRoot + "/ToastItemView.prefab";
        private const string RootPrefabPath = InstallRoot + "/ToastRootPresenter.prefab";

        public static void Install()
        {
            Directory.CreateDirectory(InstallRoot);

            var settings = LoadOrCreateSettings();
            var itemPrefab = LoadOrCreateItemPrefab();
            LoadOrCreateRootPrefab(settings, itemPrefab);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            if (!Application.isBatchMode)
                EditorUtility.DisplayDialog("ZeroEngine Toast", $"Toast assets installed under {InstallRoot}. Add ToastRootPresenter.prefab under your UI Canvas.", "OK");
        }

        private static ToastSettings LoadOrCreateSettings()
        {
            var settings = AssetDatabase.LoadAssetAtPath<ToastSettings>(SettingsPath);
            if (settings != null) return settings;

            settings = ScriptableObject.CreateInstance<ToastSettings>();
            settings.ResetToDefaults();
            AssetDatabase.CreateAsset(settings, SettingsPath);
            return settings;
        }

        private static ToastItemView LoadOrCreateItemPrefab()
        {
            var existing = AssetDatabase.LoadAssetAtPath<ToastItemView>(ItemPrefabPath);
            if (existing != null) return existing;

            var item = ToastRuntimeBootstrap.CreateItemPrefab(null, prefabLayout: true);
            try { return PrefabUtility.SaveAsPrefabAsset(item.gameObject, ItemPrefabPath).GetComponent<ToastItemView>(); }
            finally { Object.DestroyImmediate(item.gameObject); }
        }

        private static void LoadOrCreateRootPrefab(ToastSettings settings, ToastItemView itemPrefab)
        {
            if (AssetDatabase.LoadAssetAtPath<ToastRootPresenter>(RootPrefabPath) != null) return;

            var root = new GameObject("ToastRootPresenter", typeof(RectTransform), typeof(ToastRootPresenter));
            try
            {
                var rect = (RectTransform)root.transform;
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
                var items = ToastRuntimeBootstrap.CreateContainers(rect, itemPrefab, prefabLayout: true);

                // Configure would register a transient presenter with the running Toast service.
                var presenter = new SerializedObject(root.GetComponent<ToastRootPresenter>());
                presenter.FindProperty("settings").objectReferenceValue = settings;
                var containers = presenter.FindProperty("containers");
                containers.arraySize = items.Length;
                for (int i = 0; i < items.Length; i++)
                    containers.GetArrayElementAtIndex(i).objectReferenceValue = items[i];
                presenter.ApplyModifiedPropertiesWithoutUndo();
                PrefabUtility.SaveAsPrefabAsset(root, RootPrefabPath);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
