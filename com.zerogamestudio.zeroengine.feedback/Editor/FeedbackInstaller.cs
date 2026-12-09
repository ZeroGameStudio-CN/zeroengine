using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.Feedback.Editor
{
    public static class FeedbackInstaller
    {
        private const string InstallRoot = "Assets/ZeroEngineGenerated/Feedback";
        private const string ThemePath = InstallRoot + "/FeedbackUiTheme.asset";
        private const string PrefabPath = InstallRoot + "/FeedbackPanel.prefab";

        public static void Install()
        {
            Directory.CreateDirectory(InstallRoot);
            FeedbackUiTheme theme = LoadOrCreateTheme();
            LoadOrCreatePrefab(theme);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            if (UnityEngine.Object.FindAnyObjectByType<EventSystem>() == null)
            {
                Debug.LogWarning(
                    "[ZeroEngine.Feedback] No EventSystem found. Add one with the input module used by this project.");
            }

            if (theme.Font == null)
            {
                Debug.LogWarning(
                    "[ZeroEngine.Feedback] Assign a TMP font with glyphs for every supported project language.");
            }

            if (!Application.isBatchMode)
            {
                EditorUtility.DisplayDialog(
                    "ZeroEngine Feedback",
                    $"Feedback assets installed under {InstallRoot}.",
                    "OK");
            }
        }

        private static FeedbackUiTheme LoadOrCreateTheme()
        {
            Type existingType = AssetDatabase.GetMainAssetTypeAtPath(ThemePath);
            if (existingType != null || File.Exists(ThemePath))
            {
                var existing = AssetDatabase.LoadAssetAtPath<FeedbackUiTheme>(ThemePath);
                if (existing != null)
                    return existing;

                throw new InvalidOperationException(
                    $"[ZeroEngine.Feedback] Refusing to overwrite non-FeedbackUiTheme asset at {ThemePath} (found {existingType?.Name ?? "file"}).");
            }

            var theme = ScriptableObject.CreateInstance<FeedbackUiTheme>();
            AssetDatabase.CreateAsset(theme, ThemePath);
            return theme;
        }

        private static void LoadOrCreatePrefab(FeedbackUiTheme theme)
        {
            Type existingType = AssetDatabase.GetMainAssetTypeAtPath(PrefabPath);
            if (existingType != null || File.Exists(PrefabPath))
            {
                GameObject existingPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
                if (existingPrefab != null && existingPrefab.GetComponent<DefaultFeedbackPanelView>() != null)
                    return;

                throw new InvalidOperationException(
                    $"[ZeroEngine.Feedback] Refusing to overwrite existing asset without DefaultFeedbackPanelView at {PrefabPath}.");
            }

            var temporaryParent = new GameObject("FeedbackPrefabRoot", typeof(RectTransform));
            try
            {
                var configuration = new FeedbackUiConfiguration { Theme = theme };
                DefaultFeedbackPanelView view = DefaultFeedbackPanelView.Create(
                    temporaryParent.GetComponent<RectTransform>(),
                    configuration);
                PrefabUtility.SaveAsPrefabAsset(view.gameObject, PrefabPath, out bool saved);
                if (!saved)
                    throw new IOException($"[ZeroEngine.Feedback] Failed to save prefab asset at {PrefabPath}.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(temporaryParent);
            }
        }
    }
}
