using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Display.Editor
{
    public static class DisplayPolicyAssetValidator
    {
        public static IReadOnlyList<string> ValidateAsset(DisplayPolicyAsset asset)
        {
            if (asset == null)
                return new[] { "DisplayPolicyAsset reference is null." };

            return asset.Validate();
        }

        [MenuItem("Tools/ZeroEngine/Display/Validate Display Policy Assets")]
        public static void ValidateAllProjectAssets()
        {
            string[] guids = AssetDatabase.FindAssets("t:DisplayPolicyAsset");
            int warningCount = 0;
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var asset = AssetDatabase.LoadAssetAtPath<DisplayPolicyAsset>(path);
                IReadOnlyList<string> warnings = ValidateAsset(asset);
                for (int w = 0; w < warnings.Count; w++)
                {
                    warningCount++;
                    Debug.LogWarning($"[DisplayPolicyAssetValidator] {path}: {warnings[w]}", asset);
                }
            }

            Debug.Log($"[DisplayPolicyAssetValidator] Checked {guids.Length} DisplayPolicyAsset(s), warnings={warningCount}.");
        }
    }
}
