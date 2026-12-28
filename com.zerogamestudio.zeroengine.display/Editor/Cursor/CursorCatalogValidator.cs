using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Display.Editor
{
    /// <summary>
    /// Validates <see cref="CursorCatalogAsset"/> configuration and hardware cursor texture import contracts.
    /// </summary>
    public static class CursorCatalogValidator
    {
        public static IReadOnlyList<string> ValidateAsset(CursorCatalogAsset asset)
        {
            if (asset == null)
                return new[] { "CursorCatalogAsset reference is null." };

            List<string> issues = asset.ValidateDetailed();

            IReadOnlyList<CursorStyleEntry> styles = asset.Styles;
            for (int i = 0; i < styles.Count; i++)
            {
                CursorStyleEntry style = styles[i];
                if (style == null || style.UseSystemCursor)
                    continue;

                ValidateTextureSequence(
                    style.Id,
                    style.DirectFrames,
                    style.FrameAssetKeys,
                    style.Hotspot,
                    issues);

                IReadOnlyList<CursorStateFrameOverride> overrides = style.StateOverrides;
                for (int s = 0; s < overrides.Count; s++)
                {
                    CursorStateFrameOverride stateOverride = overrides[s];
                    if (stateOverride == null)
                        continue;

                    ValidateTextureSequence(
                        $"{style.Id}::{stateOverride.State}",
                        stateOverride.DirectFrames,
                        stateOverride.FrameAssetKeys,
                        stateOverride.Hotspot,
                        issues);
                }
            }

            return issues;
        }

        public static void ValidateAllProjectAssets()
        {
            string[] guids = AssetDatabase.FindAssets("t:CursorCatalogAsset");
            int warningCount = 0;
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var asset = AssetDatabase.LoadAssetAtPath<CursorCatalogAsset>(path);
                IReadOnlyList<string> issues = ValidateAsset(asset);
                for (int w = 0; w < issues.Count; w++)
                {
                    warningCount++;
                    Debug.LogWarning($"[CursorCatalogValidator] {path}: {issues[w]}", asset);
                }
            }

            Debug.Log($"[CursorCatalogValidator] Checked {guids.Length} CursorCatalogAsset(s), warnings={warningCount}.");
        }

        private static void ValidateTextureSequence(
            string label,
            IReadOnlyList<Texture2D> directFrames,
            IReadOnlyList<string> assetKeys,
            Vector2 hotspot,
            List<string> issues)
        {
            Texture2D firstFrame = null;
            if (directFrames != null && directFrames.Count > 0)
            {
                for (int i = 0; i < directFrames.Count; i++)
                    ValidateSingleTexture(label, i, directFrames[i], ref firstFrame, issues);
            }
            else if (assetKeys != null && assetKeys.Count > 0)
            {
                for (int i = 0; i < assetKeys.Count; i++)
                {
                    string key = assetKeys[i];
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        issues.Add($"style '{label}' frame[{i}] asset key is empty.");
                        continue;
                    }

                    string path = AssetDatabase.GUIDToAssetPath(key);
                    if (string.IsNullOrEmpty(path))
                        path = key;

                    var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                    if (texture == null)
                        continue; // Non-GUID Addressables labels/addresses are resolved at runtime.

                    ValidateSingleTexture(label, i, texture, ref firstFrame, issues);
                }
            }

            if (firstFrame != null && !CursorCatalogAsset.IsHotspotWithinFrame(hotspot, firstFrame))
            {
                issues.Add(
                    $"style '{label}' hotspot ({hotspot.x}, {hotspot.y}) is outside texture bounds ({firstFrame.width}x{firstFrame.height}).");
            }
        }

        private static void ValidateSingleTexture(
            string label,
            int index,
            Texture2D texture,
            ref Texture2D firstFrame,
            List<string> issues)
        {
            if (texture == null)
            {
                issues.Add($"style '{label}' frame[{index}] texture is null.");
                return;
            }

            if (firstFrame == null)
                firstFrame = texture;
            else if (texture.width != firstFrame.width || texture.height != firstFrame.height)
                issues.Add($"style '{label}' frame[{index}] size {texture.width}x{texture.height} does not match frame[0] {firstFrame.width}x{firstFrame.height}.");

            string assetPath = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(assetPath))
                return;

            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
                return;

            if (importer.textureType != TextureImporterType.Cursor)
                issues.Add($"style '{label}' frame[{index}] '{assetPath}' textureType must be Cursor.");
            if (!importer.isReadable)
                issues.Add($"style '{label}' frame[{index}] '{assetPath}' must enable Read/Write (isReadable).");
            if (importer.mipmapEnabled)
                issues.Add($"style '{label}' frame[{index}] '{assetPath}' should disable mipmaps.");
            if (!importer.alphaIsTransparency)
                issues.Add($"style '{label}' frame[{index}] '{assetPath}' should enable alphaIsTransparency.");
            if (importer.textureCompression != TextureImporterCompression.Uncompressed)
                issues.Add($"style '{label}' frame[{index}] '{assetPath}' should use Uncompressed textureCompression.");
        }
    }
}
