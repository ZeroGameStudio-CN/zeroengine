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
            bool requirePixelPerfect = asset.RequirePixelPerfect;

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
                    requirePixelPerfect,
                    issues);

                if (style.HasValidIdleFrameSource)
                {
                    ValidateTextureSequence(
                        $"{style.Id}::Idle",
                        style.DirectIdleFrames,
                        style.IdleFrameAssetKeys,
                        style.Hotspot,
                        requirePixelPerfect,
                        issues);
                }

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
                        requirePixelPerfect,
                        issues);
                }
            }

            IReadOnlyList<CursorAccessoryEntry> accessories = asset.Accessories;
            for (int i = 0; i < accessories.Count; i++)
            {
                CursorAccessoryEntry acc = accessories[i];
                if (acc == null || acc.IsDisabledAccessory || acc.FollowActiveCursorStyle)
                    continue;

                ValidateSpriteSequence(acc.Id, acc.DirectFrames, acc.FrameAssetKeys, requirePixelPerfect, issues);
                if (acc.DirectIdleFrames.Count > 0 || acc.IdleFrameAssetKeys.Count > 0)
                    ValidateSpriteSequence($"{acc.Id}::Idle", acc.DirectIdleFrames, acc.IdleFrameAssetKeys, requirePixelPerfect, issues);
                if (acc.DirectClickFrames.Count > 0 || acc.ClickFrameAssetKeys.Count > 0)
                    ValidateSpriteSequence($"{acc.Id}::Click", acc.DirectClickFrames, acc.ClickFrameAssetKeys, requirePixelPerfect, issues);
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
            bool requirePixelPerfect,
            List<string> issues)
        {
            Texture2D firstFrame = null;
            if (directFrames != null && directFrames.Count > 0)
            {
                for (int i = 0; i < directFrames.Count; i++)
                    ValidateSingleTexture(label, i, directFrames[i], ref firstFrame, requirePixelPerfect, issues);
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

                    ValidateSingleTexture(label, i, texture, ref firstFrame, requirePixelPerfect, issues);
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
            bool requirePixelPerfect,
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

            if (requirePixelPerfect && texture.filterMode != FilterMode.Point)
                issues.Add($"style '{label}' frame[{index}] must use FilterMode.Point for pixel-perfect rendering.");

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
            if (requirePixelPerfect && importer.filterMode != FilterMode.Point)
                issues.Add($"style '{label}' frame[{index}] '{assetPath}' must use FilterMode.Point.");
        }

        private static void ValidateSpriteSequence(
            string label,
            IReadOnlyList<Sprite> directFrames,
            IReadOnlyList<string> assetKeys,
            bool requirePixelPerfect,
            List<string> issues)
        {
            Sprite firstSprite = null;
            if (directFrames != null && directFrames.Count > 0)
            {
                for (int i = 0; i < directFrames.Count; i++)
                    ValidateSingleSprite(label, i, directFrames[i], ref firstSprite, requirePixelPerfect, issues);
            }
            else if (assetKeys != null && assetKeys.Count > 0)
            {
                for (int i = 0; i < assetKeys.Count; i++)
                {
                    string key = assetKeys[i];
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        issues.Add($"accessory '{label}' frame[{i}] asset key is empty.");
                        continue;
                    }

                    string path = AssetDatabase.GUIDToAssetPath(key);
                    if (string.IsNullOrEmpty(path))
                        path = key;

                    var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                    if (sprite == null)
                        continue;

                    ValidateSingleSprite(label, i, sprite, ref firstSprite, requirePixelPerfect, issues);
                }
            }
        }

        private static void ValidateSingleSprite(
            string label,
            int index,
            Sprite sprite,
            ref Sprite firstSprite,
            bool requirePixelPerfect,
            List<string> issues)
        {
            if (sprite == null)
            {
                issues.Add($"accessory '{label}' frame[{index}] sprite is null.");
                return;
            }

            if (firstSprite == null)
                firstSprite = sprite;
            else if (!Mathf.Approximately(sprite.rect.width, firstSprite.rect.width) ||
                     !Mathf.Approximately(sprite.rect.height, firstSprite.rect.height))
            {
                issues.Add(
                    $"accessory '{label}' frame[{index}] size {sprite.rect.width}x{sprite.rect.height} does not match frame[0] {firstSprite.rect.width}x{firstSprite.rect.height}.");
            }

            if (requirePixelPerfect && sprite.texture != null && sprite.texture.filterMode != FilterMode.Point)
                issues.Add($"accessory '{label}' frame[{index}] texture must use FilterMode.Point for pixel-perfect rendering.");

            string assetPath = sprite.texture != null ? AssetDatabase.GetAssetPath(sprite.texture) : string.Empty;
            if (string.IsNullOrEmpty(assetPath))
                return;

            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
                return;

            if (importer.mipmapEnabled)
                issues.Add($"accessory '{label}' frame[{index}] '{assetPath}' should disable mipmaps.");
            if (requirePixelPerfect && importer.filterMode != FilterMode.Point)
                issues.Add($"accessory '{label}' frame[{index}] '{assetPath}' must use FilterMode.Point.");
            if (requirePixelPerfect && importer.textureCompression != TextureImporterCompression.Uncompressed)
                issues.Add($"accessory '{label}' frame[{index}] '{assetPath}' should use Uncompressed textureCompression.");
        }
    }
}
