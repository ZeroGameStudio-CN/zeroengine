using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.AssetBudget
{
    public enum TextureIntakeRole
    {
        None = 0,
        LightmapExr = 1,
        PixelSprite = 2,
        PbrNormal = 3,
        PbrLinearMask = 4,
        PbrAlbedo = 5,
        UiSprite = 6,
    }

    public enum AudioIntakeRole
    {
        None = 0,
        Bgm = 1,
        LongSfx = 2,
        ShortSfx = 3,
    }

    /// <summary>
    /// Opt-in project profile driving first-import standardization in <see cref="AssetIntakePostprocessor"/>.
    /// Projects without an enabled AssetIntakeProfile incur zero postprocessor mutations.
    /// </summary>
    [CreateAssetMenu(menuName = "ZeroEngine/Asset Budget/Asset Intake Profile", fileName = "AssetIntakeProfile")]
    public sealed class AssetIntakeProfile : ScriptableObject
    {
        [Header("Activation")]
        [Tooltip("Enable automatic first-import presets (only runs when assetImporter.importSettingsMissing is true).")]
        public bool enabled = true;

        [Header("Scope")]
        public List<string> includeRoots = new List<string> { "Assets" };
        public List<string> excludePathContains = new List<string>
        {
            "/Editor/",
            "/EditorResources/",
            "/Gizmos/",
            "/Demos/",
            "/Plugins/",
            "/ThirdParty/",
            "/Tests/",
        };

        [Header("Texture Presets")]
        public bool applyTextureRules = true;
        [Tooltip("Automatically configure Standalone BC7 + Android/iPhone ASTC 4x4 on eligible mod-4 UI/PBR textures.")]
        public bool applyDesktopBc7AndMobileAstc = true;
        public List<string> pixelSpritePathContains = new List<string> { "/Pixel", "/Sprites/Pixel", "/Tiles" };
        public List<string> uiSpritePathContains = new List<string> { "/UI/", "/Sprites/", "/Portraits/" };
        public List<string> pbrPathContains = new List<string> { "/Models/", "/Materials/", "/PBR/", "/Environment/" };

        [Header("Audio Presets")]
        public bool applyAudioRules = true;
        public List<string> bgmPathContains = new List<string> { "/BGM/", "/Music/" };
        public List<string> longSfxPathContains = new List<string> { "/Voice/", "/Ambience/", "/LongSfx/" };

        [Header("3D Model Presets")]
        public bool applyModelRules = true;
        public ModelImporterMeshCompression defaultModelMeshCompression = ModelImporterMeshCompression.Medium;
        public List<string> allowedReadableMeshContains = new List<string> { "Collider", "NavMesh" };
    }

    /// <summary>
    /// Pure deterministic path and filename classifier shared by AssetBudgetScanner and AssetIntakePostprocessor.
    /// </summary>
    public static class AssetIntakeRules
    {
        private static readonly string[] PbrNormalSuffixes = { "_normal", "_nrm", "_norm", "_bump", "_n" };
        private static readonly string[] PbrLinearMaskSuffixes =
        {
            "_mask", "_orm", "_arm", "_mrao", "_roughness", "_rough", "_metallic", "_metal", "_ao", "_height", "_disp", "_opacity",
        };

        public static string NormalizePath(string path)
        {
            return string.IsNullOrEmpty(path) ? string.Empty : path.Replace('\\', '/');
        }

        public static bool IsPbrNormalStem(string stem)
        {
            if (string.IsNullOrEmpty(stem))
                return false;
            string low = stem.ToLowerInvariant();
            for (int i = 0; i < PbrNormalSuffixes.Length; i++)
            {
                if (low.EndsWith(PbrNormalSuffixes[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static bool IsPbrLinearMaskStem(string stem)
        {
            if (string.IsNullOrEmpty(stem))
                return false;
            string low = stem.ToLowerInvariant();
            for (int i = 0; i < PbrLinearMaskSuffixes.Length; i++)
            {
                if (low.EndsWith(PbrLinearMaskSuffixes[i], StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        public static bool IsPathInScope(string assetPath, AssetIntakeProfile profile)
        {
            if (profile == null || !profile.enabled || string.IsNullOrWhiteSpace(assetPath))
                return false;

            string norm = NormalizePath(assetPath);
            if (!norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return false;

            if (MatchesAny(profile.excludePathContains, norm))
                return false;

            if (profile.includeRoots == null || profile.includeRoots.Count == 0)
                return true;

            for (int i = 0; i < profile.includeRoots.Count; i++)
            {
                string root = NormalizePath(profile.includeRoots[i]).TrimEnd('/');
                if (string.IsNullOrEmpty(root))
                    continue;
                if (norm.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static TextureIntakeRole ClassifyTextureRole(string assetPath, AssetIntakeProfile profile)
        {
            if (profile == null || !profile.applyTextureRules || !IsPathInScope(assetPath, profile))
                return TextureIntakeRole.None;

            string norm = NormalizePath(assetPath);
            string ext = Path.GetExtension(norm);
            string stem = Path.GetFileNameWithoutExtension(norm);

            if (ext.Equals(".exr", StringComparison.OrdinalIgnoreCase) &&
                stem.IndexOf("lightmap", StringComparison.OrdinalIgnoreCase) >= 0)
                return TextureIntakeRole.LightmapExr;

            if (IsPbrNormalStem(stem))
                return TextureIntakeRole.PbrNormal;

            if (IsPbrLinearMaskStem(stem))
                return TextureIntakeRole.PbrLinearMask;

            if (MatchesAny(profile.pixelSpritePathContains, norm))
                return TextureIntakeRole.PixelSprite;

            if (MatchesAny(profile.pbrPathContains, norm))
                return TextureIntakeRole.PbrAlbedo;

            if (MatchesAny(profile.uiSpritePathContains, norm))
                return TextureIntakeRole.UiSprite;

            return TextureIntakeRole.None;
        }

        public static AudioIntakeRole ClassifyAudioRole(string assetPath, AssetIntakeProfile profile)
        {
            if (profile == null || !profile.applyAudioRules || !IsPathInScope(assetPath, profile))
                return AudioIntakeRole.None;

            string norm = NormalizePath(assetPath);
            if (MatchesAny(profile.bgmPathContains, norm))
                return AudioIntakeRole.Bgm;
            if (MatchesAny(profile.longSfxPathContains, norm))
                return AudioIntakeRole.LongSfx;
            return AudioIntakeRole.ShortSfx;
        }

        public static bool ShouldDisableModelReadWrite(string assetPath, AssetIntakeProfile profile)
        {
            if (profile == null || !profile.applyModelRules || !IsPathInScope(assetPath, profile))
                return false;
            return !MatchesAny(profile.allowedReadableMeshContains, NormalizePath(assetPath));
        }

        private static bool MatchesAny(List<string> tokens, string normPath)
        {
            if (tokens == null)
                return false;
            for (int i = 0; i < tokens.Count; i++)
            {
                string tok = tokens[i];
                if (!string.IsNullOrEmpty(tok) && normPath.IndexOf(tok, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
