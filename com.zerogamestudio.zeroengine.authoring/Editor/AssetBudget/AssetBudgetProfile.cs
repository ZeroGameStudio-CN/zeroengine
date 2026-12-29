using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.AssetBudget
{
    public enum BudgetSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2,
    }

    public enum BudgetCategory
    {
        TextureUncompressedRgba32 = 0,
        TextureReadableCopy = 1,
        TextureSpriteMipmap = 2,
        MeshReadableOrUncompressed = 3,
        AudioLongDecompressOnLoad = 4,
        FontLargeCollection = 5,
        MaterialDeadEmission = 6,
        UrpUnusedPipelineFeatures = 7,
        BuildGraphicsApiRedundantDx12 = 8,
        BuildIl2CppNotOptimizeSize = 9,
        TmpDynamicFontDiskBudget = 10,
        TextureNpotRgba32Fallback = 11,
        LightmapExrMipmap = 12,
        AudioMonoNormalizeTrap = 13,
        AudioMonoPhaseLoss = 14,
        PbrTextureColorSpaceMismatch = 15,
    }

    [CreateAssetMenu(menuName = "ZeroEngine/Asset Budget/Asset Budget Profile", fileName = "AssetBudgetProfile")]
    public sealed class AssetBudgetProfile : ScriptableObject
    {
        [Header("Scope")]
        public List<string> includeRoots = new List<string> { "Assets" };
        public List<string> excludePathContains = new List<string> { "/Editor/", "/Gizmos/", "/Demos/", "/TextMesh Pro/Fonts/" };

        [Header("Textures")]
        [Tooltip("Flag uncompressed RGBA32 textures at or above this byte size (width*height*4).")]
        public long maxUncompressedTextureBytes = 256L * 1024L;
        [Tooltip("Skip Point-filtered pixel art textures from automatic BC7 recommendations.")]
        public bool skipPointFilteredTextures = true;
        [Tooltip("Require dimensions divisible by 4 before recommending or applying BC7.")]
        public bool requireMultipleOfFourForBc7 = true;
        [Tooltip("Flag 2D Sprite textures that enable mipmaps.")]
        public bool flagSpriteMipmaps = true;
        [Tooltip("Flag user textures with Read/Write enabled (CPU+GPU 2x memory).")]
        public bool flagReadableTextures = true;
        public List<string> allowedReadableTextureContains = new List<string> { "Atlas", "SDF" };
        [Tooltip("Flag non-Point textures whose effective post-maxTextureSize dimensions are not divisible by 4 (RGBA32 fallback).")]
        public bool flagNpotRgba32Fallback = true;
        [Tooltip("Flag Lightmap EXR textures that enable mipmaps, streaming mipmaps, or omit ignoreMipmapLimit.")]
        public bool flagLightmapExrMipmaps = true;
        [Tooltip("Flag 3D PBR NormalMap / linear mask (_ORM/_Mask/_Roughness/_Metallic/_AO) color-space mismatches (opt-in).")]
        public bool flagPbrColorSpaceMismatch = false;

        [Header("Meshes")]
        [Tooltip("Flag .asset meshes larger than this file threshold with m_IsReadable=1 or m_MeshCompression<Medium.")]
        public long minMeshAssetBytes = 32L * 1024L;
        public bool flagReadableMeshes = true;
        public bool flagUncompressedMeshes = true;
        public List<string> allowedReadableMeshContains = new List<string> { "Collider", "NavMesh" };

        [Header("Audio")]
        [Tooltip("Flag DecompressOnLoad clips at or above this duration (seconds).")]
        public float maxDecompressOnLoadSeconds = 0.8f;
        public List<string> allowedDecompressAudioContains = new List<string>();
        [Tooltip("Flag AudioClips pairing forceToMono=true with normalize=true (causes +3..+9 dB 0 dBFS peak spikes).")]
        public bool flagAudioMonoNormalizeTrap = true;
        [Tooltip("Flag stereo 16-bit PCM WAV files with forceToMono=true whose L/R mono downmix exceeds maxAudioMonoPhaseLossDb.")]
        public bool flagAudioMonoPhaseLoss = true;
        public float maxAudioMonoPhaseLossDb = 2.5f;

        [Header("Fonts")]
        [Tooltip("Flag raw .ttc/.otf/.ttf font binaries larger than this byte threshold for localization subsetting.")]
        public long maxFontBinaryBytes = 8L * 1024L * 1024L;
        [Tooltip("Flag dynamic TMP_FontAsset files exceeding this disk size budget (bytes).")]
        public long maxDynamicTmpFontAssetBytes = 4L * 1024L * 1024L;

        [Header("Materials & Shaders")]
        [Tooltip("Flag URP/Lit materials with dead black _EMISSION keyword or missing EmissiveIsBlack lightmap flag.")]
        public bool flagDeadUrpLitEmission = true;

        [Header("URP & Player Build Settings")]
        [Tooltip("Flag URP pipeline assets that enable TerrainHoles when no TerrainData exists in the project.")]
        public bool flagUrpUnusedTerrainHoles = false;
        [Tooltip("Flag URP pipeline assets that enable ReflectionProbeBlending or ReflectionProbeBoxProjection.")]
        public bool flagUrpReflectionProbeFeatures = false;
        [Tooltip("Flag Windows Standalone builds that include Direct3D12 alongside Direct3D11.")]
        public bool flagRedundantWindowsDx12 = false;
        [Tooltip("Flag Standalone IL2CPP builds that do not use OptimizeSize code generation.")]
        public bool flagIl2CppNotOptimizeSize = false;
    }

    [Serializable]
    public sealed class AssetBudgetFinding
    {
        public string assetPath;
        public BudgetCategory category;
        public BudgetSeverity severity;
        public bool autoFixSafe;
        public long estVramSavedBytes;
        public long estCpuRamSavedBytes;
        public long estDiskSavedBytes;
        public string detail;
        public string recommendedAction;
    }

    [Serializable]
    public sealed class AssetBudgetReport
    {
        public string profileName;
        public string scannedAtUtc;
        public int scannedTextures;
        public int scannedMeshes;
        public int scannedAudioClips;
        public int scannedFonts;
        public int scannedMaterials;
        public int scannedPipelineAssets;
        public long totalEstVramSavedBytes;
        public long totalEstCpuRamSavedBytes;
        public long totalEstDiskSavedBytes;
        public List<AssetBudgetFinding> findings = new List<AssetBudgetFinding>();
    }
}
