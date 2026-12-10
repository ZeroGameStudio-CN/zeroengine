using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.AssetBudget.Tests
{
    public sealed class AssetBudgetTests
    {
        private string _tempFolder;

        [SetUp]
        public void SetUp()
        {
            _tempFolder = "Assets/_TempAssetBudgetTests_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Directory.CreateDirectory(_tempFolder);
            AssetDatabase.Refresh();
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_tempFolder) && AssetDatabase.IsValidFolder(_tempFolder))
                AssetDatabase.DeleteAsset(_tempFolder);
            AssetDatabase.Refresh();
        }

        [Test]
        public void ScannerAndFixer_RespectGuardsAndApplySafeTextureAndMeshFixes()
        {
            string uiPath = WriteTempPng("ui_rgba.png", 64, 64);
            string scaledPath = WriteTempPng("scaled_nonmod4.png", 130, 130);
            string pixelPath = WriteTempPng("pixel_point.png", 64, 64);
            string normalPath = WriteTempPng("normal_map.png", 64, 64);
            string spriteMipPath = WriteTempPng("sprite_mip.png", 64, 64);
            string meshPath = CreateTempMeshAsset("baked_relief.asset");
            AssetDatabase.ImportAsset(uiPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(scaledPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(pixelPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(normalPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(spriteMipPath, ImportAssetOptions.ForceSynchronousImport);

            ConfigureTexture(uiPath, TextureImporterType.Default, FilterMode.Bilinear, false, TextureImporterCompression.Uncompressed);
            ConfigureTexture(scaledPath, TextureImporterType.Default, FilterMode.Bilinear, false, TextureImporterCompression.Uncompressed, maxSize: 64);
            ConfigureTexture(pixelPath, TextureImporterType.Sprite, FilterMode.Point, false, TextureImporterCompression.Uncompressed);
            ConfigureTexture(normalPath, TextureImporterType.NormalMap, FilterMode.Bilinear, false, TextureImporterCompression.Uncompressed);
            ConfigureTexture(spriteMipPath, TextureImporterType.Sprite, FilterMode.Bilinear, true, TextureImporterCompression.CompressedHQ);

            var profile = ScriptableObject.CreateInstance<AssetBudgetProfile>();
            try
            {
                profile.name = "TestProfile";
                profile.includeRoots = new List<string> { _tempFolder };
                profile.excludePathContains = new List<string>();
                profile.maxUncompressedTextureBytes = 4L * 1024L;
                profile.minMeshAssetBytes = 128L;
                profile.skipPointFilteredTextures = true;
                profile.requireMultipleOfFourForBc7 = true;
                profile.flagSpriteMipmaps = true;
                profile.flagReadableMeshes = true;
                profile.flagUncompressedMeshes = true;

                AssetBudgetReport before = AssetBudgetScanner.Scan(profile);
                Assert.That(before.scannedTextures, Is.EqualTo(5));
                Assert.That(before.scannedMeshes, Is.EqualTo(1));

                Assert.That(before.findings.Any(f => f.assetPath == uiPath && f.category == BudgetCategory.TextureUncompressedRgba32 && f.autoFixSafe), Is.True);
                Assert.That(before.findings.Any(f => f.assetPath == scaledPath && f.category == BudgetCategory.TextureUncompressedRgba32 && f.autoFixSafe), Is.True);
                Assert.That(before.findings.Any(f => f.assetPath == pixelPath && f.category == BudgetCategory.TextureUncompressedRgba32), Is.False, "Point-filtered pixel art must be skipped.");
                Assert.That(before.findings.Any(f => f.assetPath == normalPath && f.category == BudgetCategory.TextureUncompressedRgba32), Is.False, "NormalMap must never be converted to BC7.");
                Assert.That(before.findings.Any(f => f.assetPath == spriteMipPath && f.category == BudgetCategory.TextureSpriteMipmap && f.autoFixSafe), Is.True);
                Assert.That(before.findings.Any(f => f.assetPath == meshPath && f.category == BudgetCategory.MeshReadableOrUncompressed && f.autoFixSafe), Is.True);

                int applied = AssetBudgetFixer.ApplySafeFixes(before.findings);
                Assert.That(applied, Is.EqualTo(4));

                var scaledImp = (TextureImporter)AssetImporter.GetAtPath(scaledPath);
                var scaledSt = scaledImp.GetPlatformTextureSettings("Standalone");
                Assert.That(scaledSt.overridden, Is.True);
                Assert.That(scaledSt.maxTextureSize, Is.EqualTo(64), "Standalone override must preserve the default maxTextureSize cap.");
                Assert.That(scaledSt.format, Is.EqualTo(TextureImporterFormat.BC7));

                var uiImp = (TextureImporter)AssetImporter.GetAtPath(uiPath);
                var uiSt = uiImp.GetPlatformTextureSettings("Standalone");
                Assert.That(uiSt.overridden, Is.True);
                Assert.That(uiSt.format, Is.EqualTo(TextureImporterFormat.BC7));
                var uiAndroid = uiImp.GetPlatformTextureSettings("Android");
                Assert.That(uiAndroid.overridden, Is.True);
                Assert.That(uiAndroid.format, Is.EqualTo(TextureImporterFormat.ASTC_4x4));
                var uiIphone = uiImp.GetPlatformTextureSettings("iPhone");
                Assert.That(uiIphone.overridden, Is.True);
                Assert.That(uiIphone.format, Is.EqualTo(TextureImporterFormat.ASTC_4x4));

                var spriteImp = (TextureImporter)AssetImporter.GetAtPath(spriteMipPath);
                Assert.That(spriteImp.mipmapEnabled, Is.False);

                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
                var meshSo = new SerializedObject(mesh);
                Assert.That(meshSo.FindProperty("m_MeshCompression").intValue, Is.EqualTo(2));
                Assert.That(meshSo.FindProperty("m_IsReadable").boolValue, Is.True, "Auto-fix must not clear m_IsReadable without consumer verification.");

                AssetBudgetReport after = AssetBudgetScanner.Scan(profile);
                Assert.That(after.findings.Count(f => f.autoFixSafe), Is.EqualTo(0));
                Assert.That(AssetBudgetScanner.FormatSummary(after), Does.Contain("AssetBudget[TestProfile]"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void WorkspacePanelProvider_CreatesPanelForDeclaredIdOnly()
        {
            var provider = new AssetBudgetWorkspacePanelProvider();
            Assert.That(provider.CreatePanel("asset-budget"), Is.Not.Null);
            Assert.That(provider.CreatePanel("unknown-id"), Is.Null);

            string manifestPath = Path.GetFullPath("Packages/com.zerogamestudio.zeroengine.asset-budget/Editor/ZeroEngineDashboardModule.json");
            Assert.That(File.Exists(manifestPath), Is.True, "Dashboard module manifest must exist.");
            string json = File.ReadAllText(manifestPath);
            Assert.That(json, Does.Contain("\"providerId\": \"zeroengine.asset-budget\""));
            Assert.That(json, Does.Contain("\"schemaVersion\": 2"));
        }

        [Test]
        public void ScannerAndFixer_DetectsAndClearsDeadUrpLitEmissionWhenShaderAvailable()
        {
            var urpLit = Shader.Find("Universal Render Pipeline/Lit");
            if (urpLit == null)
            {
                Assert.Pass("URP/Lit shader is not installed in this test host.");
                return;
            }

            string deadPath = $"{_tempFolder}/dead_emission.mat";
            string livePath = $"{_tempFolder}/live_emission.mat";
            var deadMat = new Material(urpLit);
            deadMat.EnableKeyword("_EMISSION");
            deadMat.SetColor("_EmissionColor", Color.black);
            deadMat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            AssetDatabase.CreateAsset(deadMat, deadPath);

            var liveMat = new Material(urpLit);
            liveMat.EnableKeyword("_EMISSION");
            liveMat.SetColor("_EmissionColor", Color.white);
            AssetDatabase.CreateAsset(liveMat, livePath);
            AssetDatabase.SaveAssets();

            var profile = ScriptableObject.CreateInstance<AssetBudgetProfile>();
            try
            {
                profile.name = "MaterialTestProfile";
                profile.includeRoots = new List<string> { _tempFolder };
                profile.excludePathContains = new List<string>();
                profile.flagDeadUrpLitEmission = true;

                AssetBudgetReport before = AssetBudgetScanner.Scan(profile);
                Assert.That(before.findings.Any(f => f.assetPath == deadPath && f.category == BudgetCategory.MaterialDeadEmission && f.autoFixSafe), Is.True);
                Assert.That(before.findings.Any(f => f.assetPath == livePath && f.category == BudgetCategory.MaterialDeadEmission), Is.False);

                int applied = AssetBudgetFixer.ApplySafeFixes(before.findings);
                Assert.That(applied, Is.EqualTo(1));

                var fixedMat = AssetDatabase.LoadAssetAtPath<Material>(deadPath);
                Assert.That(fixedMat.IsKeywordEnabled("_EMISSION"), Is.False);
                Assert.That(fixedMat.globalIlluminationFlags, Is.EqualTo(MaterialGlobalIlluminationFlags.EmissiveIsBlack));

                AssetBudgetReport after = AssetBudgetScanner.Scan(profile);
                Assert.That(after.findings.Any(f => f.category == BudgetCategory.MaterialDeadEmission), Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        private string WriteTempPng(string fileName, int width, int height)
        {
            string assetPath = $"{_tempFolder}/{fileName}";
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                var pixels = new Color32[width * height];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = new Color32((byte)(i & 255), (byte)((i >> 3) & 255), 180, 255);
                tex.SetPixels32(pixels);
                tex.Apply(false, false);
                File.WriteAllBytes(assetPath, tex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
            return assetPath;
        }

        private static void ConfigureTexture(
            string assetPath,
            TextureImporterType type,
            FilterMode filter,
            bool mipmap,
            TextureImporterCompression compression,
            int maxSize = 2048)
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            imp.textureType = type;
            imp.filterMode = filter;
            imp.mipmapEnabled = mipmap;
            imp.textureCompression = compression;
            imp.maxTextureSize = maxSize;
            imp.isReadable = false;
            imp.SaveAndReimport();
        }

        private string CreateTempMeshAsset(string fileName)
        {
            string assetPath = $"{_tempFolder}/{fileName}";
            var mesh = new Mesh { name = "TempBakedRelief" };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            AssetDatabase.CreateAsset(mesh, assetPath);
            AssetDatabase.SaveAssets();
            return assetPath;
        }
    }
}
