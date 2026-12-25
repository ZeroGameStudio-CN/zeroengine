using System;
using UnityEditor;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZGS.DataToolkit.Editor
{
    internal static class DataToolkitUiResources
    {
        private const string StyleSheetPath = "Packages/com.zerogamestudio.zeroengine.authoring/Editor/DataToolkit/UI/ZeDataToolkit.uss";
        private static StyleSheet cachedSheet;
        private static bool resolved;

        static DataToolkitUiResources()
        {
            EditorApplication.projectChanged += Invalidate;
        }

        public static void AttachStyles(VisualElement root, bool? isDarkOverride = null)
        {
            ZeTheme.Attach(root, isDarkOverride);
            EnsureSheetLoaded();
            if (cachedSheet != null && !root.styleSheets.Contains(cachedSheet))
                root.styleSheets.Add(cachedSheet);
        }

        public static void Invalidate()
        {
            cachedSheet = null;
            resolved = false;
        }

        private static void EnsureSheetLoaded()
        {
            if (resolved)
                return;
            resolved = true;

            cachedSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (cachedSheet != null)
                return;

            string[] guids = AssetDatabase.FindAssets("ZeDataToolkit t:StyleSheet");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!string.IsNullOrEmpty(path) &&
                    path.EndsWith("ZeDataToolkit.uss", StringComparison.OrdinalIgnoreCase))
                {
                    cachedSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                    if (cachedSheet != null)
                        return;
                }
            }
        }
    }
}
