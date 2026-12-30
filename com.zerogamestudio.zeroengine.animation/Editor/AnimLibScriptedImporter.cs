using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using ZeroEngine.Animation;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    /// <summary>单真源 .animlib 导入器（v3）：一次性烘焙扁平 AnimLibraryBlob 及全图集 0..N 主/次级贴图与地址。</summary>
    [ScriptedImporter(3, "animlib")]
    public sealed class AnimLibScriptedImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            string full = ResolvePhysicalPath(ctx.assetPath);
            if (string.IsNullOrEmpty(full) || !File.Exists(full)) { ctx.LogImportError($"找不到 .animlib 源文件：{ctx.assetPath}"); return; }
            if (!AnimLibraryJsonCodec.TryParse(File.ReadAllText(full), out AnimLibraryBlob blob, out string err)) { ctx.LogImportError($"[.animlib] 校验失败 ({ctx.assetPath})：\n{err}"); return; }

            ValidateUpstreamGeometry(ctx, blob);
            var diffuses = new Texture2D[blob.AtlasCount];
            var diffuseAddresses = new string[blob.AtlasCount];
            var secBindings = new List<AnimLibraryAsset.SecondaryTextureBinding>();

            for (int a = 0; a < blob.AtlasCount; a++)
            {
                ref AnimAtlasBlob atlas = ref blob.Atlases[a];
                int aw = atlas.CanvasWidth * atlas.Columns, ah = atlas.CanvasHeight * atlas.Rows;
                diffuseAddresses[a] = IsProjectAssetPath(atlas.DiffuseAssetPath) ? string.Empty : (atlas.DiffuseAssetPath ?? string.Empty);
                diffuses[a] = LoadAndValidateTexture(ctx, atlas.DiffuseAssetPath, aw, ah, a == 0 ? "主漫反射图集" : $"附加漫反射图集[{a}]");
                if (atlas.SecondaryMaps == null) continue;
                for (int i = 0; i < atlas.SecondaryMaps.Length; i++)
                {
                    ref AnimSecondaryMapBlob sp = ref atlas.SecondaryMaps[i];
                    int ew = sp.Kind == AnimSecondaryMapKind.Palette ? sp.ExpectedWidth : (sp.ExpectedWidth > 0 ? sp.ExpectedWidth : aw);
                    int eh = sp.Kind == AnimSecondaryMapKind.Palette ? sp.ExpectedHeight : (sp.ExpectedHeight > 0 ? sp.ExpectedHeight : ah);
                    secBindings.Add(new AnimLibraryAsset.SecondaryTextureBinding(sp.Kind, LoadAndValidateTexture(ctx, sp.AssetPath, ew, eh, $"图集[{a}]配对贴图({sp.Kind})"), sp.AssetPath, a));
                }
            }

            AnimLibraryAsset asset = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            asset.name = blob.LibraryId.Raw;
            asset.InitializeImportedData(blob, diffuses, secBindings.ToArray(), diffuseAddresses.Length > 0 ? diffuseAddresses[0] : string.Empty, diffuseAddresses);
            ctx.AddObjectToAsset("AnimLibrary", asset);
            ctx.SetMainObject(asset);
        }

        public static bool IsProjectAssetPath(string p) => !string.IsNullOrWhiteSpace(p) && (p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) || p.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase));

        public static string ResolvePhysicalPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return string.Empty;
            if (assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                if (info != null && !string.IsNullOrEmpty(info.resolvedPath) && !string.IsNullOrEmpty(info.assetPath))
                {
                    string norm = assetPath.Replace('\\', '/'), pref = info.assetPath.Replace('\\', '/').TrimEnd('/');
                    if (norm.Length > pref.Length && norm.StartsWith(pref + "/", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(Path.Combine(info.resolvedPath, norm.Substring(pref.Length + 1)));
                    if (string.Equals(norm, pref, StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(info.resolvedPath);
                }
            }
            return Path.GetFullPath(assetPath);
        }

        private static void ValidateUpstreamGeometry(AssetImportContext ctx, AnimLibraryBlob blob)
        {
            string gp = blob.SourceGeometryPath;
            if (string.IsNullOrWhiteSpace(gp)) return;
            if (IsProjectAssetPath(gp)) ctx.DependsOnSourceAsset(gp);
            string full = ResolvePhysicalPath(gp);
            if (string.IsNullOrEmpty(full) || !File.Exists(full)) { ctx.LogImportError($"[.animlib] 上游几何文件不存在：{gp}"); return; }
            if (!gp.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return;
            if (!AnimLibraryJsonCodec.TryParseAsepriteGeometry(File.ReadAllText(full), out AsepriteGeometrySummary sum, out string err)) { ctx.LogImportError($"[.animlib] 上游几何解析失败 ({gp})：{err}"); return; }
            if (blob.AtlasCount > 0)
            {
                int ew = blob.Atlases[0].CanvasWidth * blob.Atlases[0].Columns, eh = blob.Atlases[0].CanvasHeight * blob.Atlases[0].Rows;
                if (sum.ImageWidth > 0 && sum.ImageHeight > 0 && (sum.ImageWidth != ew || sum.ImageHeight != eh))
                    ctx.LogImportError($"[.animlib] 上游几何尺寸 {sum.ImageWidth}x{sum.ImageHeight} 与声明网格 {ew}x{eh} 不匹配 ({gp})。");
            }
        }

        private static Texture2D LoadAndValidateTexture(AssetImportContext ctx, string path, int ew, int eh, string label)
        {
            if (string.IsNullOrWhiteSpace(path) || !IsProjectAssetPath(path)) return null;
            ctx.DependsOnArtifact(path);
            Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex == null) { ctx.LogImportError($"[.animlib] 找不到 {label}：{path}"); return null; }
            if (ew > 0 && eh > 0 && (tex.width != ew || tex.height != eh)) ctx.LogImportError($"[.animlib] {label} 实际尺寸 {tex.width}x{tex.height} 与声明 {ew}x{eh} 不一致 ({path})。");
            return tex;
        }
    }
}
