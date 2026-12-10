using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace ZeroEngine.Localization.Tmp.Editor
{
    public static class TmpFontAssetTools
    {
        private static readonly string[] CleanRouteableMaterialKeywords =
        {
            "UNDERLAY_ON",
            "OUTLINE_ON",
        };

        private static readonly string[] CleanRouteableMaterialFloatProperties =
        {
            "_FaceDilate",
            "_OutlineWidth",
            "_UnderlayDilate",
            "_UnderlayOffsetX",
            "_UnderlayOffsetY",
            "_UnderlaySoftness",
        };

        public static TMP_FontAsset CreateOrUpdateStaticFontAssetFromFile(
            string sourceFontAbsolutePath,
            int sourceFaceIndex,
            string assetPath,
            string characters,
            int pointSize = 48,
            int padding = 5,
            int atlasWidth = 2048,
            int atlasHeight = 2048,
            bool enableMultiAtlas = true,
            bool clearSourceReferences = true)
        {
            if (string.IsNullOrWhiteSpace(sourceFontAbsolutePath) || !File.Exists(sourceFontAbsolutePath))
                throw new FileNotFoundException("Source font file not found.", sourceFontAbsolutePath);
            if (string.IsNullOrWhiteSpace(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException("Asset path must be a project-relative Assets/ path.", nameof(assetPath));

            var generated = TMP_FontAsset.CreateFontAsset(
                sourceFontAbsolutePath,
                sourceFaceIndex,
                pointSize,
                padding,
                GlyphRenderMode.SDFAA,
                atlasWidth,
                atlasHeight);
            if (generated == null)
            {
                throw new InvalidOperationException(
                    $"Failed to create TMP font asset from '{sourceFontAbsolutePath}' (face {sourceFaceIndex}).");
            }

            return FinalizeStaticFontAsset(
                generated,
                assetPath,
                characters,
                enableMultiAtlas,
                clearSourceReferences);
        }

        public static TMP_FontAsset CreateOrUpdateStaticFontAsset(
            Font sourceFont,
            string assetPath,
            string characters,
            int pointSize = 48,
            int padding = 5,
            int atlasWidth = 2048,
            int atlasHeight = 2048,
            bool enableMultiAtlas = true,
            bool clearSourceReferences = true)
        {
            if (sourceFont == null)
                throw new ArgumentNullException(nameof(sourceFont));
            if (string.IsNullOrWhiteSpace(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.Ordinal))
                throw new ArgumentException("Asset path must be a project-relative Assets/ path.", nameof(assetPath));

            var generated = TMP_FontAsset.CreateFontAsset(
                sourceFont,
                pointSize,
                padding,
                GlyphRenderMode.SDFAA,
                atlasWidth,
                atlasHeight,
                AtlasPopulationMode.Dynamic,
                enableMultiAtlas);
            if (generated == null)
                throw new InvalidOperationException($"Failed to create TMP font asset from '{sourceFont.name}'.");

            return FinalizeStaticFontAsset(
                generated,
                assetPath,
                characters,
                enableMultiAtlas,
                clearSourceReferences);
        }

        private static TMP_FontAsset FinalizeStaticFontAsset(
            TMP_FontAsset generated,
            string assetPath,
            string characters,
            bool enableMultiAtlas,
            bool clearSourceReferences)
        {
            generated.isMultiAtlasTexturesEnabled = enableMultiAtlas;
            generated.name = Path.GetFileNameWithoutExtension(assetPath);
            if (generated.material != null)
                generated.material.name = generated.name + " Material";
            NameAtlasTextures(generated);

            if (!string.IsNullOrEmpty(characters))
            {
                generated.TryAddCharacters(characters, out _);
                NameAtlasTextures(generated);
            }

            generated.atlasPopulationMode = AtlasPopulationMode.Static;
            generated.isMultiAtlasTexturesEnabled = enableMultiAtlas && (generated.atlasTextures?.Length ?? 0) > 1;
            generated.fallbackFontAssetTable ??= new List<TMP_FontAsset>();
            generated.fallbackFontAssetTable.Clear();
            EnsureCleanRouteableMaterial(generated);
            if (clearSourceReferences)
                ClearStaticFontSourceReferences(generated);

            EnsureAssetFolder(assetPath);
            return SaveGeneratedFontAsset(generated, assetPath);
        }

        public static TMP_FontAsset SaveGeneratedFontAsset(TMP_FontAsset generated, string assetPath)
        {
            if (generated == null)
                throw new ArgumentNullException(nameof(generated));

            EnsureAssetFolder(assetPath);
            var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(generated, assetPath);
                if (generated.atlasTextures != null)
                {
                    foreach (var tex in generated.atlasTextures)
                    {
                        if (tex != null)
                            AssetDatabase.AddObjectToAsset(tex, generated);
                    }
                }
                if (generated.material != null)
                    AssetDatabase.AddObjectToAsset(generated.material, generated);

                EditorUtility.SetDirty(generated);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
            }

            var generatedAtlases = (generated.atlasTextures ?? Array.Empty<Texture2D>())
                .Where(t => t != null)
                .ToArray();
            var generatedMaterial = generated.material;

            var allSubAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            var existingAtlases = allSubAssets.OfType<Texture2D>().ToList();
            Material existingMaterial = existing.material;
            if (existingMaterial == null)
                existingMaterial = allSubAssets.OfType<Material>().FirstOrDefault();

            var targetAtlases = new Texture2D[generatedAtlases.Length];
            var destroyTempAtlases = new List<Texture2D>();
            for (int i = 0; i < generatedAtlases.Length; i++)
            {
                if (i < existingAtlases.Count && existingAtlases[i] != null)
                {
                    EditorUtility.CopySerialized(generatedAtlases[i], existingAtlases[i]);
                    targetAtlases[i] = existingAtlases[i];
                    destroyTempAtlases.Add(generatedAtlases[i]);
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(generatedAtlases[i], existing);
                    targetAtlases[i] = generatedAtlases[i];
                }
            }

            var keptSet = new HashSet<Object>(targetAtlases) { existing };
            Material targetMaterial;
            bool destroyTempMaterial = false;
            if (existingMaterial != null && generatedMaterial != null)
            {
                EditorUtility.CopySerialized(generatedMaterial, existingMaterial);
                targetMaterial = existingMaterial;
                destroyTempMaterial = true;
            }
            else
            {
                if (generatedMaterial != null)
                    AssetDatabase.AddObjectToAsset(generatedMaterial, existing);
                targetMaterial = generatedMaterial;
            }
            if (targetMaterial != null)
                keptSet.Add(targetMaterial);

            foreach (var subAsset in allSubAssets)
            {
                if (subAsset != null && !keptSet.Contains(subAsset))
                {
                    AssetDatabase.RemoveObjectFromAsset(subAsset);
                    Object.DestroyImmediate(subAsset, allowDestroyingAssets: true);
                }
            }

            if (targetMaterial != null && targetAtlases.Length > 0 && targetAtlases[0] != null)
                targetMaterial.SetTexture(ShaderUtilities.ID_MainTex, targetAtlases[0]);

            // Rebind temporary font to persistent sub-assets before CopySerialized, then detach
            // before DestroyImmediate so Unity 6 TMP_FontAsset.OnDestroy never destroys persistent sub-assets.
            generated.atlasTextures = targetAtlases;
            generated.material = targetMaterial;
            EditorUtility.CopySerialized(generated, existing);
            existing.ReadFontAssetDefinition();

            generated.atlasTextures = Array.Empty<Texture2D>();
            generated.material = null;
            Object.DestroyImmediate(generated);
            if (destroyTempMaterial && generatedMaterial != null)
                Object.DestroyImmediate(generatedMaterial);
            foreach (var tempAtlas in destroyTempAtlases)
            {
                if (tempAtlas != null)
                    Object.DestroyImmediate(tempAtlas);
            }

            foreach (var atlas in targetAtlases)
            {
                if (atlas != null)
                    EditorUtility.SetDirty(atlas);
            }
            if (targetMaterial != null)
                EditorUtility.SetDirty(targetMaterial);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
        }

        public static void ClearStaticFontSourceReferences(TMP_FontAsset fontAsset)
        {
            if (fontAsset == null)
                return;

            using var serializedFont = new SerializedObject(fontAsset);
            serializedFont.Update();
            SetObjectReference(serializedFont, "m_SourceFontFile", null);
            SetObjectReference(serializedFont, "m_SourceFontFile_EditorRef", null);

            var sourceFontGuid = serializedFont.FindProperty("m_SourceFontFileGUID");
            if (sourceFontGuid != null)
                sourceFontGuid.stringValue = string.Empty;

            var sourceFontPath = serializedFont.FindProperty("m_SourceFontFilePath");
            if (sourceFontPath != null)
                sourceFontPath.stringValue = string.Empty;

            var creationSettings = serializedFont.FindProperty("m_CreationSettings");
            if (creationSettings != null)
            {
                var creationSourceGuid = creationSettings.FindPropertyRelative("sourceFontFileGUID");
                if (creationSourceGuid != null)
                    creationSourceGuid.stringValue = string.Empty;

                var creationSourceName = creationSettings.FindPropertyRelative("sourceFontFileName");
                if (creationSourceName != null)
                    creationSourceName.stringValue = string.Empty;
            }

            serializedFont.ApplyModifiedPropertiesWithoutUndo();
        }

        public static bool EnsureCleanRouteableMaterial(TMP_FontAsset fontAsset)
        {
            if (fontAsset == null || fontAsset.material == null)
                return false;

            bool changed = false;
            var material = fontAsset.material;
            foreach (string keyword in CleanRouteableMaterialKeywords)
            {
                if (material.IsKeywordEnabled(keyword))
                {
                    material.DisableKeyword(keyword);
                    changed = true;
                }
            }

            foreach (string property in CleanRouteableMaterialFloatProperties)
            {
                if (material.HasProperty(property) && !Mathf.Approximately(material.GetFloat(property), 0f))
                {
                    material.SetFloat(property, 0f);
                    changed = true;
                }
            }

            if (changed)
                EditorUtility.SetDirty(material);
            return changed;
        }

        public static bool EnsureDynamicFontRuntimeData(TMP_FontAsset fontAsset)
        {
            if (fontAsset == null)
                return false;

            using var serializedFont = new SerializedObject(fontAsset);
            serializedFont.Update();
            bool changed = false;

            var populationMode = serializedFont.FindProperty("m_AtlasPopulationMode");
            if (populationMode != null && populationMode.intValue != (int)AtlasPopulationMode.Dynamic)
            {
                populationMode.intValue = (int)AtlasPopulationMode.Dynamic;
                changed = true;
            }

            var clearOnBuild = serializedFont.FindProperty("m_ClearDynamicDataOnBuild");
            if (clearOnBuild != null && clearOnBuild.boolValue)
            {
                clearOnBuild.boolValue = false;
                changed = true;
            }

            serializedFont.ApplyModifiedPropertiesWithoutUndo();
            if (changed)
                EditorUtility.SetDirty(fontAsset);
            return changed;
        }

        public static bool EnsureFallbackFont(TMP_FontAsset primaryFont, TMP_FontAsset fallbackFont)
        {
            if (primaryFont == null || fallbackFont == null || primaryFont == fallbackFont)
                return false;

            primaryFont.fallbackFontAssetTable ??= new List<TMP_FontAsset>();
            if (primaryFont.fallbackFontAssetTable.Contains(fallbackFont))
                return false;

            primaryFont.fallbackFontAssetTable.Add(fallbackFont);
            EditorUtility.SetDirty(primaryFont);
            return true;
        }

        public static int PruneUnusedAtlasTextures(TMP_FontAsset fontAsset)
        {
            if (fontAsset == null || !EditorUtility.IsPersistent(fontAsset))
                return 0;

            string path = AssetDatabase.GetAssetPath(fontAsset);
            var assets = AssetDatabase.LoadAllAssetsAtPath(path);
            var textures = assets.OfType<Texture2D>().ToArray();
            if (textures.Length == 0)
                return 0;

            var referenced = new HashSet<Texture2D>();
            foreach (var asset in assets)
            {
                if (asset == null || asset is Texture2D)
                    continue;
                using var serialized = new SerializedObject(asset);
                var iterator = serialized.GetIterator();
                while (iterator.Next(true))
                {
                    if (iterator.propertyType == SerializedPropertyType.ObjectReference &&
                        iterator.objectReferenceValue is Texture2D tex &&
                        AssetDatabase.GetAssetPath(tex) == path)
                    {
                        referenced.Add(tex);
                    }
                }
            }

            int removed = 0;
            foreach (var texture in textures)
            {
                if (referenced.Contains(texture))
                    continue;
                AssetDatabase.RemoveObjectFromAsset(texture);
                Object.DestroyImmediate(texture, allowDestroyingAssets: true);
                removed++;
            }

            if (removed > 0)
            {
                EditorUtility.SetDirty(fontAsset);
                AssetDatabase.SaveAssetIfDirty(fontAsset);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }

            return removed;
        }

        private static void NameAtlasTextures(TMP_FontAsset fontAsset)
        {
            if (fontAsset == null || fontAsset.atlasTextures == null)
                return;
            for (int i = 0; i < fontAsset.atlasTextures.Length; i++)
            {
                var tex = fontAsset.atlasTextures[i];
                if (tex != null)
                    tex.name = i == 0 ? fontAsset.name + " Atlas" : $"{fontAsset.name} Atlas {i}";
            }
        }

        private static void SetObjectReference(SerializedObject serialized, string propertyName, Object value)
        {
            var property = serialized.FindProperty(propertyName);
            if (property != null)
                property.objectReferenceValue = value;
        }

        private static void EnsureAssetFolder(string assetPath)
        {
            string folder = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(folder) || folder == "Assets")
                return;

            string current = "Assets";
            foreach (string segment in folder.Substring("Assets/".Length).Split('/'))
            {
                string next = current + "/" + segment;
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, segment);
                current = next;
            }
        }
    }
}
