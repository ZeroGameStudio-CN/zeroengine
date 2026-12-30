using System;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.AssetBudget
{
    /// <summary>
    /// Opt-in first-import standardizer for new textures, audio clips, and 3D models.
    /// Safety invariants:
    /// - Default-off behind <c>ZE_ASSET_INTAKE_ENABLED</c> so installing or upgrading the package
    ///   never introduces an <see cref="AssetPostprocessor"/> callback hash change or AIP V2
    ///   project-wide reimport storm in consumer projects.
    /// - When enabled, strictly gated on <c>assetImporter.importSettingsMissing</c> and an enabled
    ///   <see cref="AssetIntakeProfile"/> asset so existing assets are never mutated on reimport.
    /// </summary>
#if ZE_ASSET_INTAKE_ENABLED
    public sealed class AssetIntakePostprocessor : AssetPostprocessor
    {
        private static bool s_profileCacheLoaded;
        private static AssetIntakeProfile s_cachedProfile;

        public static void InvalidateProfileCache()
        {
            s_profileCacheLoaded = false;
            s_cachedProfile = null;
        }

        private static AssetIntakeProfile ResolveActiveProfile()
        {
            if (s_profileCacheLoaded)
            {
                if (s_cachedProfile != null)
                    return s_cachedProfile.enabled ? s_cachedProfile : null;
                return null;
            }

            s_profileCacheLoaded = true;
            s_cachedProfile = null;
            string[] guids = AssetDatabase.FindAssets("t:AssetIntakeProfile");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var candidate = AssetDatabase.LoadAssetAtPath<AssetIntakeProfile>(path);
                if (candidate != null && candidate.enabled)
                {
                    s_cachedProfile = candidate;
                    break;
                }
            }
            return s_cachedProfile;
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (!s_profileCacheLoaded)
                return;

            if (ContainsProfileCandidate(importedAssets) ||
                ContainsProfileCandidate(deletedAssets) ||
                ContainsProfileCandidate(movedAssets) ||
                ContainsProfileCandidate(movedFromAssetPaths))
            {
                InvalidateProfileCache();
            }
        }

        private static bool ContainsProfileCandidate(string[] paths)
        {
            if (paths == null)
                return false;
            for (int i = 0; i < paths.Length; i++)
            {
                string p = paths[i];
                if (!string.IsNullOrEmpty(p) &&
                    p.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) &&
                    p.IndexOf("Intake", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private void OnPreprocessTexture()
        {
            var importer = assetImporter as TextureImporter;
            if (importer == null || !importer.importSettingsMissing)
                return;

            AssetIntakeProfile profile = ResolveActiveProfile();
            if (profile == null)
                return;

            TextureIntakeRole role = AssetIntakeRules.ClassifyTextureRole(assetPath, profile);
            if (role == TextureIntakeRole.None)
                return;

            switch (role)
            {
                case TextureIntakeRole.LightmapExr:
                    importer.mipmapEnabled = false;
                    importer.streamingMipmaps = false;
                    importer.ignoreMipmapLimit = true;
                    break;

                case TextureIntakeRole.PixelSprite:
                    importer.textureType = TextureImporterType.Sprite;
                    importer.filterMode = FilterMode.Point;
                    importer.mipmapEnabled = false;
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    importer.isReadable = false;
                    break;

                case TextureIntakeRole.PbrNormal:
                    importer.textureType = TextureImporterType.NormalMap;
                    importer.mipmapEnabled = true;
                    importer.isReadable = false;
                    break;

                case TextureIntakeRole.PbrLinearMask:
                    importer.sRGBTexture = false;
                    importer.mipmapEnabled = true;
                    importer.isReadable = false;
                    break;

                case TextureIntakeRole.PbrAlbedo:
                    importer.sRGBTexture = true;
                    importer.mipmapEnabled = true;
                    importer.isReadable = false;
                    if (profile.applyDesktopBc7AndMobileAstc)
                        TryApplyBc7AndAstc4x4IfMod4(importer);
                    break;

                case TextureIntakeRole.UiSprite:
                    importer.textureType = TextureImporterType.Sprite;
                    importer.mipmapEnabled = false;
                    importer.isReadable = false;
                    if (profile.applyDesktopBc7AndMobileAstc)
                        TryApplyBc7AndAstc4x4IfMod4(importer);
                    break;
            }
        }

        private void OnPreprocessAudio()
        {
            var importer = assetImporter as AudioImporter;
            if (importer == null || !importer.importSettingsMissing)
                return;

            AssetIntakeProfile profile = ResolveActiveProfile();
            if (profile == null)
                return;

            AudioIntakeRole role = AssetIntakeRules.ClassifyAudioRole(assetPath, profile);
            if (role == AudioIntakeRole.None)
                return;

            if (role == AudioIntakeRole.Bgm)
            {
                importer.forceToMono = false;
                var def = importer.defaultSampleSettings;
                def.loadType = AudioClipLoadType.Streaming;
                importer.defaultSampleSettings = def;
                AssetBudgetFixer.DisableAudioNormalize(importer);
            }
            else if (role == AudioIntakeRole.LongSfx)
            {
                var def = importer.defaultSampleSettings;
                def.loadType = AudioClipLoadType.CompressedInMemory;
                importer.defaultSampleSettings = def;
                if (importer.forceToMono)
                    AssetBudgetFixer.DisableAudioNormalize(importer);
            }
            else if (role == AudioIntakeRole.ShortSfx && importer.forceToMono)
            {
                AssetBudgetFixer.DisableAudioNormalize(importer);
            }
        }

        private void OnPreprocessModel()
        {
            var importer = assetImporter as ModelImporter;
            if (importer == null || !importer.importSettingsMissing)
                return;

            AssetIntakeProfile profile = ResolveActiveProfile();
            if (profile == null || !profile.applyModelRules || !AssetIntakeRules.IsPathInScope(assetPath, profile))
                return;

            if (AssetIntakeRules.ShouldDisableModelReadWrite(assetPath, profile))
                importer.isReadable = false;

            if (importer.meshCompression < profile.defaultModelMeshCompression)
                importer.meshCompression = profile.defaultModelMeshCompression;
        }

        private static void TryApplyBc7AndAstc4x4IfMod4(TextureImporter importer)
        {
            importer.GetSourceTextureWidthAndHeight(out int w, out int h);
            if (w <= 0 || h <= 0)
                return;

            int maxSz = importer.maxTextureSize > 0 ? importer.maxTextureSize : 2048;
            int ew = w, eh = h;
            if (Math.Max(ew, eh) > maxSz)
            {
                float s = (float)maxSz / Math.Max(ew, eh);
                ew = Math.Max(1, Mathf.RoundToInt(ew * s));
                eh = Math.Max(1, Mathf.RoundToInt(eh * s));
            }
            if (ew % 4 != 0 || eh % 4 != 0)
                return;

            var st = importer.GetPlatformTextureSettings("Standalone");
            if (st == null || string.IsNullOrEmpty(st.name))
                st = new TextureImporterPlatformSettings { name = "Standalone" };
            if (!st.overridden)
            {
                st.overridden = true;
                st.maxTextureSize = maxSz;
                st.format = TextureImporterFormat.BC7;
                st.textureCompression = TextureImporterCompression.CompressedHQ;
                st.compressionQuality = 100;
                st.crunchedCompression = false;
                importer.SetPlatformTextureSettings(st);
            }

            foreach (string mobilePlat in new[] { "Android", "iPhone" })
            {
                var mp = importer.GetPlatformTextureSettings(mobilePlat);
                if (mp == null || string.IsNullOrEmpty(mp.name))
                    mp = new TextureImporterPlatformSettings { name = mobilePlat };
                if (mp.overridden)
                    continue;
                mp.overridden = true;
                mp.maxTextureSize = maxSz;
                mp.format = TextureImporterFormat.ASTC_4x4;
                mp.textureCompression = TextureImporterCompression.CompressedHQ;
                mp.compressionQuality = 100;
                mp.crunchedCompression = false;
                importer.SetPlatformTextureSettings(mp);
            }
        }
    }
#else
    public static class AssetIntakePostprocessor
    {
        public static void InvalidateProfileCache() { }
    }
#endif
}
