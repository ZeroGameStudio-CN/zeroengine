using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    public sealed class AnimLibAuditSummary
    {
        public int TotalCount { get; }
        public int ValidCount { get; }
        public int InvalidCount { get; }
        public int StrictProductionIssueCount { get; }
        public IReadOnlyList<string> Findings { get; }
        public bool IsValid => InvalidCount == 0 && StrictProductionIssueCount == 0;

        public AnimLibAuditSummary(int totalCount, int validCount, int invalidCount, int strictProductionIssueCount, List<string> findings)
        {
            TotalCount = totalCount;
            ValidCount = validCount;
            InvalidCount = invalidCount;
            StrictProductionIssueCount = strictProductionIssueCount;
            Findings = findings ?? new List<string>();
        }
    }

    /// <summary>通用项目级 .animlib 静态审计工具（不依赖任何消费端项目程序集）。</summary>
    public static class AnimLibAuditUtility
    {
        public static AnimLibAuditSummary AuditProject(bool strictProductionGate = false, string[] searchFolders = null)
        {
            var findings = new List<string>();
            string[] guids = searchFolders != null && searchFolders.Length > 0
                ? AssetDatabase.FindAssets("t:AnimLibraryAsset", searchFolders)
                : AssetDatabase.FindAssets("t:AnimLibraryAsset", new[] { "Assets" });

            int valid = 0;
            int invalid = 0;
            int strictIssues = 0;

            var strictOptions = new AnimValidationOptions
            {
                RequireProductionReady = true,
                RequireOffensiveContactMarker = true
            };

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                AnimLibraryAsset asset = AssetDatabase.LoadAssetAtPath<AnimLibraryAsset>(path);
                if (asset == null)
                {
                    invalid++;
                    findings.Add($"[ERROR] {path}: 无法加载为 AnimLibraryAsset。");
                    continue;
                }

                if (!AnimLibraryJsonParser.TryParse(asset.CanonicalJson, out AnimLibraryDef compiled, out string parseError))
                {
                    invalid++;
                    findings.Add($"[ERROR] {path}: {parseError}");
                    continue;
                }

                string fullPath = AnimLibScriptedImporter.ResolvePhysicalPath(path);
                if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
                {
                    string diskHash = AnimLibraryJsonParser.ComputeSha256Hex(File.ReadAllText(fullPath));
                    if (!string.Equals(diskHash, asset.SourceHash, StringComparison.Ordinal))
                    {
                        invalid++;
                        findings.Add($"[ERROR] {path}: 磁盘 SHA-256 与导入资产 SourceHash 不一致。");
                        continue;
                    }
                }

                if (ValidateImportedAssetBindings(path, asset, compiled, findings))
                {
                    invalid++;
                    continue;
                }

                valid++;
                if (strictProductionGate)
                {
                    AnimValidationResult strict = AnimLibraryValidator.Validate(compiled, strictOptions);
                    if (!strict.IsValid)
                    {
                        strictIssues += strict.Issues.Count;
                        for (int j = 0; j < strict.Issues.Count; j++)
                        {
                            findings.Add($"[PROD] {path}: {strict.Issues[j]}");
                        }
                    }
                }
            }

            return new AnimLibAuditSummary(guids.Length, valid, invalid, strictIssues, findings);
        }

        private static bool ValidateImportedAssetBindings(
            string assetPath,
            AnimLibraryAsset asset,
            AnimLibraryDef compiled,
            List<string> findings)
        {
            bool failed = false;
            int gridW = compiled.Atlas.CanvasWidth * compiled.Atlas.Columns;
            int gridH = compiled.Atlas.CanvasHeight * compiled.Atlas.Rows;

            if (AnimLibScriptedImporter.IsProjectAssetPath(compiled.Atlas.DiffuseAssetPath))
            {
                Texture2D diffuse = asset.DiffuseTexture;
                if (diffuse == null)
                {
                    failed = true;
                    findings.Add($"[ERROR] {assetPath}: 缺少绑定的主漫反射图集 ({compiled.Atlas.DiffuseAssetPath})。");
                }
                else if (gridW > 0 && gridH > 0 && (diffuse.width != gridW || diffuse.height != gridH))
                {
                    failed = true;
                    findings.Add($"[ERROR] {assetPath}: 主漫反射图集实际尺寸 {diffuse.width}x{diffuse.height} 与声明网格 {gridW}x{gridH} 不一致。");
                }
            }

            IReadOnlyList<AnimSecondaryMapSpec> specs = compiled.Atlas.SecondaryMaps;
            for (int i = 0; i < specs.Count; i++)
            {
                AnimSecondaryMapSpec spec = specs[i];
                if (!AnimLibScriptedImporter.IsProjectAssetPath(spec.AssetPath))
                {
                    continue;
                }

                Texture2D secTex = asset.GetDirectSecondaryTexture(spec.Kind);
                if (secTex == null)
                {
                    failed = true;
                    findings.Add($"[ERROR] {assetPath}: 缺少绑定的配对附加贴图 {spec.Kind} ({spec.AssetPath})。");
                    continue;
                }

                int expectedW = spec.Kind == AnimSecondaryMapKind.Palette
                    ? spec.ExpectedWidth
                    : (spec.ExpectedWidth > 0 ? spec.ExpectedWidth : gridW);
                int expectedH = spec.Kind == AnimSecondaryMapKind.Palette
                    ? spec.ExpectedHeight
                    : (spec.ExpectedHeight > 0 ? spec.ExpectedHeight : gridH);

                if (expectedW > 0 && expectedH > 0 && (secTex.width != expectedW || secTex.height != expectedH))
                {
                    failed = true;
                    findings.Add($"[ERROR] {assetPath}: 配对附加贴图 {spec.Kind} 实际尺寸 {secTex.width}x{secTex.height} 与声明 {expectedW}x{expectedH} 不一致。");
                }
            }

            if (!string.IsNullOrWhiteSpace(compiled.SourceGeometryPath))
            {
                string fullGeom = AnimLibScriptedImporter.ResolvePhysicalPath(compiled.SourceGeometryPath);
                if (string.IsNullOrEmpty(fullGeom) || !File.Exists(fullGeom))
                {
                    failed = true;
                    findings.Add($"[ERROR] {assetPath}: 声明的上游几何文件不存在 ({compiled.SourceGeometryPath})。");
                }
                else if (compiled.SourceGeometryPath.EndsWith(".aseprite.json", StringComparison.OrdinalIgnoreCase)
                    || compiled.SourceGeometryPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    if (!AnimLibAsepriteGeometryParser.TryParse(File.ReadAllText(fullGeom), out AsepriteGeometrySummary summary, out string geomErr))
                    {
                        failed = true;
                        findings.Add($"[ERROR] {assetPath}: 上游几何文件解析失败 ({compiled.SourceGeometryPath}): {geomErr}");
                    }
                    else if (summary.ImageWidth > 0 && summary.ImageHeight > 0
                        && (summary.ImageWidth != gridW || summary.ImageHeight != gridH))
                    {
                        failed = true;
                        findings.Add($"[ERROR] {assetPath}: 上游几何尺寸 {summary.ImageWidth}x{summary.ImageHeight} 与声明网格 {gridW}x{gridH} 不一致。");
                    }
                }
            }

            return failed;
        }
    }
}
