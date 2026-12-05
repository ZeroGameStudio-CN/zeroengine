using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.AssetBudget
{
    public static class AssetBudgetFixer
    {
        public static int ApplySafeFixes(IEnumerable<AssetBudgetFinding> findings)
        {
            if (findings == null)
                return 0;

            int applied = 0;
            var meshFixes = new List<string>();
            var texBc7Fixes = new List<string>();
            var texMipFixes = new List<string>();
            var audioFixes = new List<string>();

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
                    case BudgetCategory.AudioLongDecompressOnLoad:
                        audioFixes.Add(f.assetPath);
                        break;
                    case BudgetCategory.MeshReadableOrUncompressed:
                        meshFixes.Add(f.assetPath);
                        break;
                }
            }

            if (texBc7Fixes.Count > 0 || texMipFixes.Count > 0 || audioFixes.Count > 0)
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
                        if (w % 4 != 0 || h % 4 != 0)
                            continue;
                        var st = imp.GetPlatformTextureSettings("Standalone");
                        st.overridden = true;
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
                var so = new SerializedObject(mesh);
                var propComp = so.FindProperty("m_MeshCompression");
                if (propComp != null && propComp.intValue < 2)
                {
                    propComp.intValue = 2;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(mesh);
                    applied++;
                }
            }

            if (applied > 0)
                AssetDatabase.SaveAssets();
            return applied;
        }
    }
}
