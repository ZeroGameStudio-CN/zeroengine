using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.AssetBudget
{
    public static class AssetBudgetFixer
    {
        public static bool IsAudioNormalizeEnabled(AudioImporter importer)
        {
            if (importer == null)
                return false;
            using var so = new SerializedObject(importer);
            var prop = so.FindProperty("m_Normalize") ?? so.FindProperty("normalize");
            return prop != null && prop.boolValue;
        }

        public static bool DisableAudioNormalize(AudioImporter importer)
        {
            if (importer == null)
                return false;
            using var so = new SerializedObject(importer);
            var prop = so.FindProperty("m_Normalize") ?? so.FindProperty("normalize");
            if (prop == null || !prop.boolValue)
                return false;
            prop.boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
            return true;
        }

        public static int ApplySafeFixes(IEnumerable<AssetBudgetFinding> findings)
        {
            if (findings == null)
                return 0;

            int applied = 0;
            var meshFixes = new List<string>();
            var texBc7Fixes = new List<string>();
            var texMipFixes = new List<string>();
            var lightmapExrFixes = new List<string>();
            var pbrColorFixes = new List<string>();
            var audioFixes = new List<string>();
            var audioNormalizeFixes = new List<string>();
            var materialFixes = new List<string>();
            var urpPipelineFixes = new List<AssetBudgetFinding>();
            bool fixDx12 = false;
            bool fixIl2CppSize = false;

            foreach (var f in findings)
            {
                if (f == null || !f.autoFixSafe || string.IsNullOrEmpty(f.assetPath))
                    continue;
                switch (f.category)
                {
                    case BudgetCategory.TextureUncompressedRgba32:
                        texBc7Fixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.TextureSpriteMipmap:
                        texMipFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.LightmapExrMipmap:
                        lightmapExrFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.PbrTextureColorSpaceMismatch:
                        pbrColorFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.AudioLongDecompressOnLoad:
                        audioFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.AudioMonoNormalizeTrap:
                        audioNormalizeFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.MeshReadableOrUncompressed:
                        meshFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.MaterialDeadEmission:
                        materialFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.UrpUnusedPipelineFeatures:
                        urpPipelineFixes.Add(f);
                        break;
                    case BudgetCategory.BuildGraphicsApiRedundantDx12:
                        fixDx12 = true;
                        break;
                    case BudgetCategory.BuildIl2CppNotOptimizeSize:
                        fixIl2CppSize = true;
                        break;
                }
            }

            if (texBc7Fixes.Count > 0 || texMipFixes.Count > 0 || lightmapExrFixes.Count > 0 ||
                pbrColorFixes.Count > 0 || audioFixes.Count > 0 || audioNormalizeFixes.Count > 0)
            {
                AssetDatabase.StartAssetEditing();
                try
                {
                    foreach (string path in texBc7Fixes)
                    {
                        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                        if (imp == null || imp.textureType == TextureImporterType.NormalMap || imp.filterMode == FilterMode.Point)
                            continue;
                        imp.GetSourceTextureWidthAndHeight(out int w, out int h);
                        var st = imp.GetPlatformTextureSettings("Standalone");
                        int targetMaxSize = (st != null && st.overridden) ? st.maxTextureSize : imp.maxTextureSize;
                        int ew = w, eh = h;
                        if (Math.Max(ew, eh) > targetMaxSize && targetMaxSize > 0)
                        {
                            float s = (float)targetMaxSize / Math.Max(ew, eh);
                            ew = Math.Max(1, Mathf.RoundToInt(ew * s));
                            eh = Math.Max(1, Mathf.RoundToInt(eh * s));
                        }
                        if (ew % 4 != 0 || eh % 4 != 0)
                            continue;
                        st.overridden = true;
                        st.maxTextureSize = targetMaxSize;
                        st.format = TextureImporterFormat.BC7;
                        st.textureCompression = TextureImporterCompression.CompressedHQ;
                        st.compressionQuality = 100;
                        st.crunchedCompression = false;
                        imp.SetPlatformTextureSettings(st);

                        // Apply matching mobile overrides (ASTC 4x4, 8 bpp) so Android and iOS benefit alongside Desktop.
                        foreach (string mobilePlat in new[] { "Android", "iPhone" })
                        {
                            var mp = imp.GetPlatformTextureSettings(mobilePlat);
                            if (mp == null || string.IsNullOrEmpty(mp.name))
                                mp = new TextureImporterPlatformSettings { name = mobilePlat };
                            if (mp.overridden)
                            {
                                if (mp.maxTextureSize > st.maxTextureSize)
                                {
                                    mp.maxTextureSize = st.maxTextureSize;
                                    imp.SetPlatformTextureSettings(mp);
                                }
                                continue;
                            }
                            mp.overridden = true;
                            mp.maxTextureSize = st.maxTextureSize;
                            mp.resizeAlgorithm = st.resizeAlgorithm;
                            mp.format = TextureImporterFormat.ASTC_4x4;
                            mp.textureCompression = TextureImporterCompression.CompressedHQ;
                            mp.compressionQuality = 100;
                            mp.crunchedCompression = false;
                            imp.SetPlatformTextureSettings(mp);
                        }

                        imp.SaveAndReimport();
                        applied++;
                    }

                    foreach (string path in texMipFixes)
                    {
                        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                        if (imp == null || imp.textureType != TextureImporterType.Sprite || !imp.mipmapEnabled)
                            continue;
                        imp.mipmapEnabled = false;
                        imp.SaveAndReimport();
                        applied++;
                    }

                    foreach (string path in lightmapExrFixes)
                    {
                        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                        if (imp == null)
                            continue;
                        bool changed = false;
                        if (imp.mipmapEnabled) { imp.mipmapEnabled = false; changed = true; }
                        if (imp.streamingMipmaps) { imp.streamingMipmaps = false; changed = true; }
                        if (!imp.ignoreMipmapLimit) { imp.ignoreMipmapLimit = true; changed = true; }
                        if (changed)
                        {
                            imp.SaveAndReimport();
                            applied++;
                        }
                    }

                    foreach (string path in pbrColorFixes)
                    {
                        var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                        if (imp == null)
                            continue;
                        string stem = Path.GetFileNameWithoutExtension(path);
                        bool changed = false;
                        if (AssetIntakeRules.IsPbrNormalStem(stem) && imp.textureType != TextureImporterType.NormalMap)
                        {
                            imp.textureType = TextureImporterType.NormalMap;
                            changed = true;
                        }
                        else if (AssetIntakeRules.IsPbrLinearMaskStem(stem) && imp.sRGBTexture)
                        {
                            imp.sRGBTexture = false;
                            changed = true;
                        }
                        if (changed)
                        {
                            imp.SaveAndReimport();
                            applied++;
                        }
                    }

                    foreach (string path in audioNormalizeFixes)
                    {
                        var imp = AssetImporter.GetAtPath(path) as AudioImporter;
                        if (imp == null || !imp.forceToMono)
                            continue;
                        if (DisableAudioNormalize(imp))
                        {
                            imp.SaveAndReimport();
                            applied++;
                        }
                    }

                    foreach (string path in audioFixes)
                    {
                        var imp = AssetImporter.GetAtPath(path) as AudioImporter;
                        if (imp == null)
                            continue;
                        bool changed = false;
                        var def = imp.defaultSampleSettings;
                        if (def.loadType == AudioClipLoadType.DecompressOnLoad)
                        {
                            def.loadType = AudioClipLoadType.CompressedInMemory;
                            imp.defaultSampleSettings = def;
                            changed = true;
                        }
                        foreach (string audioPlat in new[] { "Standalone", "Android", "iPhone" })
                        {
                            if (!imp.ContainsSampleSettingsOverride(audioPlat))
                                continue;
                            var ov = imp.GetOverrideSampleSettings(audioPlat);
                            if (ov.loadType == AudioClipLoadType.DecompressOnLoad)
                            {
                                ov.loadType = AudioClipLoadType.CompressedInMemory;
                                imp.SetOverrideSampleSettings(audioPlat, ov);
                                changed = true;
                            }
                        }
                        if (changed)
                        {
                            imp.SaveAndReimport();
                            applied++;
                        }
                    }
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                }
            }

            foreach (string path in meshFixes)
            {
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (!mesh || mesh.vertexCount <= 0 || mesh.bounds.size.magnitude > 100f)
                    continue;
                using var so = new SerializedObject(mesh);
                var propComp = so.FindProperty("m_MeshCompression");
                if (propComp != null && propComp.intValue < 2)
                {
                    propComp.intValue = 2;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(mesh);
                    applied++;
                }
            }

            foreach (string path in materialFixes)
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null || mat.shader == null ||
                    !string.Equals(mat.shader.name, "Universal Render Pipeline/Lit", StringComparison.Ordinal))
                    continue;
                if (!mat.IsKeywordEnabled("_EMISSION"))
                    continue;
                if (mat.HasProperty("_EmissionMap") && mat.GetTexture("_EmissionMap") != null)
                    continue;
                if (mat.HasProperty("_EmissionColor") && mat.GetColor("_EmissionColor").maxColorComponent > 0.0001f)
                    continue;

                mat.DisableKeyword("_EMISSION");
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                EditorUtility.SetDirty(mat);
                applied++;
            }

            foreach (var finding in urpPipelineFixes)
            {
                var asset = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(finding.assetPath);
                if (asset == null)
                    continue;
                using var so = new SerializedObject(asset);
                bool changed = false;
                if (finding.detail != null && finding.detail.Contains("m_SupportsTerrainHoles=1", StringComparison.Ordinal))
                {
                    var prop = so.FindProperty("m_SupportsTerrainHoles");
                    if (prop != null && prop.boolValue)
                    {
                        prop.boolValue = false;
                        changed = true;
                    }
                }
                if (finding.detail != null && finding.detail.Contains("m_ReflectionProbeBlending=1", StringComparison.Ordinal))
                {
                    var prop = so.FindProperty("m_ReflectionProbeBlending");
                    if (prop != null && prop.boolValue)
                    {
                        prop.boolValue = false;
                        changed = true;
                    }
                }
                if (finding.detail != null && finding.detail.Contains("m_ReflectionProbeBoxProjection=1", StringComparison.Ordinal))
                {
                    var prop = so.FindProperty("m_ReflectionProbeBoxProjection");
                    if (prop != null && prop.boolValue)
                    {
                        prop.boolValue = false;
                        changed = true;
                    }
                }
                if (changed)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(asset);
                    applied++;
                }
            }

            if (fixDx12)
            {
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
                applied++;
            }

            if (fixIl2CppSize)
            {
                PlayerSettings.SetIl2CppCodeGeneration(NamedBuildTarget.Standalone, Il2CppCodeGeneration.OptimizeSize);
                applied++;
            }

            if (applied > 0)
                AssetDatabase.SaveAssets();
            return applied;
        }
    }
}
