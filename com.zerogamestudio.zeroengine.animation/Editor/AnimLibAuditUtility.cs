using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Animation;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    public sealed class AnimLibAuditReport
    {
        public readonly int TotalCount, ValidCount, InvalidCount, StrictIssueCount, LegacyControllerCount, LegacyClipCount;
        public readonly IReadOnlyList<string> Findings;
        public bool PassedBasic => InvalidCount == 0;
        public bool PassedStrictProduction => InvalidCount == 0 && StrictIssueCount == 0;

        public AnimLibAuditReport(int total, int valid, int invalid, int strict, int ctrls, int clips, List<string> findings)
        {
            TotalCount = total; ValidCount = valid; InvalidCount = invalid; StrictIssueCount = strict;
            LegacyControllerCount = ctrls; LegacyClipCount = clips; Findings = findings ?? new List<string>();
        }
    }

    /// <summary>项目级 .animlib 静态审计与严格生产门禁检查工具。</summary>
    public static class AnimLibAuditUtility
    {
        public static AnimLibAuditReport RunAudit(bool strictProductionGate = false, string[] searchFolders = null)
        {
            string[] folders = searchFolders != null && searchFolders.Length > 0 ? searchFolders : new[] { "Assets" };
            string[] guids = AssetDatabase.FindAssets("t:AnimLibraryAsset", folders);
            var findings = new List<string>();
            int valid = 0, invalid = 0, strictIssues = 0;
            var strictOpt = new AnimValidationOptions { RequireProductionReady = true, RequireOffensiveContactMarker = true };

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                AnimLibraryAsset asset = AssetDatabase.LoadAssetAtPath<AnimLibraryAsset>(path);
                AnimLibraryBlob blob = asset != null ? asset.GetCompiled() : null;
                if (asset == null || blob == null)
                { invalid++; findings.Add($"[ERROR] {path}: 无法加载已烘焙的 AnimLibraryBlob。"); continue; }

                string full = AnimLibScriptedImporter.ResolvePhysicalPath(path);
                if (!string.IsNullOrEmpty(full) && File.Exists(full))
                {
                    string diskHash = AnimLibraryJsonCodec.ComputeSha256Hex(File.ReadAllText(full));
                    if (!string.Equals(diskHash, asset.SourceHash, StringComparison.Ordinal))
                    { invalid++; findings.Add($"[ERROR] {path}: 磁盘 SHA-256 与导入缓存不一致，请重导。"); continue; }
                }

                AnimValidationResult basic = AnimLibraryValidator.Validate(blob);
                if (!basic.IsValid)
                {
                    invalid++;
                    for (int k = 0; k < basic.Issues.Length; k++) findings.Add($"[ERROR] {path}: {basic.Issues[k]}");
                    continue;
                }

                if (ValidateBindings(path, asset, blob, findings)) { invalid++; continue; }
                valid++;

                if (strictProductionGate)
                {
                    AnimValidationResult strict = AnimLibraryValidator.Validate(blob, strictOpt);
                    if (!strict.IsValid)
                    {
                        strictIssues += strict.Issues.Length;
                        for (int k = 0; k < strict.Issues.Length; k++) findings.Add($"[PROD] {path}: {strict.Issues[k]}");
                    }
                }
            }

            int legacyCtrls = AssetDatabase.FindAssets("t:AnimatorController", folders).Length;
            int legacyClips = AssetDatabase.FindAssets("t:AnimationClip", folders).Length;
            return new AnimLibAuditReport(guids.Length, valid, invalid, strictIssues, legacyCtrls, legacyClips, findings);
        }

        private static bool ValidateBindings(string path, AnimLibraryAsset asset, AnimLibraryBlob blob, List<string> findings)
        {
            bool failed = false;
            for (int a = 0; a < blob.AtlasCount; a++)
            {
                ref AnimAtlasBlob at = ref blob.Atlases[a];
                if (!AnimLibScriptedImporter.IsProjectAssetPath(at.DiffuseAssetPath)) continue;
                Texture2D tex = asset.GetDiffuseTexture(a);
                int w = at.CanvasWidth * at.Columns, h = at.CanvasHeight * at.Rows;
                if (tex == null) { failed = true; findings.Add($"[ERROR] {path}: 缺少图集[{a}] 贴图 ({at.DiffuseAssetPath})。"); }
                else if (w > 0 && h > 0 && (tex.width != w || tex.height != h))
                { failed = true; findings.Add($"[ERROR] {path}: 图集[{a}] 尺寸 {tex.width}x{tex.height} 与声明 {w}x{h} 不一致。"); }
            }

            if (blob.AtlasCount > 0 && blob.Atlases[0].SecondaryMaps != null)
            {
                int mainW = blob.Atlases[0].CanvasWidth * blob.Atlases[0].Columns;
                int mainH = blob.Atlases[0].CanvasHeight * blob.Atlases[0].Rows;
                for (int i = 0; i < blob.Atlases[0].SecondaryMaps.Length; i++)
                {
                    ref AnimSecondaryMapBlob sp = ref blob.Atlases[0].SecondaryMaps[i];
                    if (!AnimLibScriptedImporter.IsProjectAssetPath(sp.AssetPath)) continue;
                    Texture2D st = asset.GetDirectSecondaryTexture(sp.Kind);
                    int ew = sp.Kind == AnimSecondaryMapKind.Palette ? sp.ExpectedWidth : (sp.ExpectedWidth > 0 ? sp.ExpectedWidth : mainW);
                    int eh = sp.Kind == AnimSecondaryMapKind.Palette ? sp.ExpectedHeight : (sp.ExpectedHeight > 0 ? sp.ExpectedHeight : mainH);
                    if (st == null) { failed = true; findings.Add($"[ERROR] {path}: 缺少附加贴图 {sp.Kind} ({sp.AssetPath})。"); }
                    else if (ew > 0 && eh > 0 && (st.width != ew || st.height != eh))
                    { failed = true; findings.Add($"[ERROR] {path}: 附加贴图 {sp.Kind} 尺寸 {st.width}x{st.height} 与声明 {ew}x{eh} 不一致。"); }
                }
            }

            if (!string.IsNullOrWhiteSpace(blob.SourceGeometryPath))
            {
                string full = AnimLibScriptedImporter.ResolvePhysicalPath(blob.SourceGeometryPath);
                if (string.IsNullOrEmpty(full) || !File.Exists(full))
                { failed = true; findings.Add($"[ERROR] {path}: 上游几何文件不存在 ({blob.SourceGeometryPath})。"); }
            }
            return failed;
        }
    }
}
