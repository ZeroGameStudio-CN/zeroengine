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
    /// <summary>
    /// 单真源 .animlib 导入器（v2.1）：导入期一次性编译烘焙扁平 AnimLibraryBlob，
    /// 完整导入与校验全部主/附加图集（Atlas 0..N）的漫反射、次级贴图（Normal/Emission/Mask/Palette）与 Addressables 地址。
    /// </summary>
    [ScriptedImporter(3, "animlib")]
    public sealed class AnimLibScriptedImporter : ScriptedImporter
    {
        public override void OnImportAsset(AssetImportContext ctx)
        {
            string fullPath = ResolvePhysicalPath(ctx.assetPath);
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
            {
                ctx.LogImportError($"找不到 .animlib 源文件：{ctx.assetPath}");
                return;
            }

            string rawJson = File.ReadAllText(fullPath);
            if (!AnimLibraryJsonCodec.TryParse(rawJson, out AnimLibraryBlob blob, out string err))
            {
                ctx.LogImportError($"[.animlib] 校验失败 ({ctx.assetPath})：\n{err}");
                return;
            }

            ValidateUpstreamGeometry(ctx, blob);

            var diffuses = new Texture2D[blob.AtlasCount];
            var diffuseAddresses = new string[blob.AtlasCount];
            var secBindings = new List<AnimLibraryAsset.SecondaryTextureBinding>();

            for (int a = 0; a < blob.AtlasCount; a++)
            {
                ref AnimAtlasBlob atlas = ref blob.Atlases[a];
                int atlasW = atlas.CanvasWidth * atlas.Columns;
                int atlasH = atlas.CanvasHeight * atlas.Rows;
                diffuseAddresses[a] = !IsProjectAssetPath(atlas.DiffuseAssetPath) ? (atlas.DiffuseAssetPath ?? string.Empty) : string.Empty;
                diffuses[a] = LoadAndValidateTexture(ctx, atlas.DiffuseAssetPath, atlasW, atlasH,
                    a == 0 ? "主漫反射图集" : $"附加漫反射图集[{a}]");

                if (atlas.SecondaryMaps == null) continue;
                for (int i = 0; i < atlas.SecondaryMaps.Length; i++)
                {
                    ref AnimSecondaryMapBlob sp = ref atlas.SecondaryMaps[i];
                    int expW = sp.Kind == AnimSecondaryMapKind.Palette ? sp.ExpectedWidth : (sp.ExpectedWidth > 0 ? sp.ExpectedWidth : atlasW);
                    int expH = sp.Kind == AnimSecondaryMapKind.Palette ? sp.ExpectedHeight : (sp.ExpectedHeight > 0 ? sp.ExpectedHeight : atlasH);
                    Texture2D secTex = LoadAndValidateTexture(ctx, sp.AssetPath, expW, expH, $"图集[{a}]配对贴图({sp.Kind})");
                    secBindings.Add(new AnimLibraryAsset.SecondaryTextureBinding(sp.Kind, secTex, sp.AssetPath, a));
                }
            }

            AnimLibraryAsset asset = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            asset.name = blob.LibraryId.Raw;
            asset.InitializeImportedData(blob, diffuses, secBindings.ToArray(),
                diffuseAddresses.Length > 0 ? diffuseAddresses[0] : string.Empty, diffuseAddresses);
            ctx.AddObjectToAsset("AnimLibrary", asset);
            ctx.SetMainObject(asset);
        }

        public static bool IsProjectAssetPath(string p) =>
            !string.IsNullOrWhiteSpace(p)
            && (p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) || p.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase));

        public static string ResolvePhysicalPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return string.Empty;
            if (assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                if (info != null && !string.IsNullOrEmpty(info.resolvedPath) && !string.IsNullOrEmpty(info.assetPath))
                {
                    string norm = assetPath.Replace('\\', '/');
                    string pref = info.assetPath.Replace('\\', '/').TrimEnd('/');
                    if (norm.Length > pref.Length && norm.StartsWith(pref + "/", StringComparison.OrdinalIgnoreCase))
                        return Path.GetFullPath(Path.Combine(info.resolvedPath, norm.Substring(pref.Length + 1)));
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

            if (!AnimLibraryJsonCodec.TryParseAsepriteGeometry(File.ReadAllText(full), out AsepriteGeometrySummary sum, out string err))
            { ctx.LogImportError($"[.animlib] 上游几何解析失败 ({gp})：{err}"); return; }
            if (blob.AtlasCount > 0)
            {
                int expW = blob.Atlases[0].CanvasWidth * blob.Atlases[0].Columns;
                int expH = blob.Atlases[0].CanvasHeight * blob.Atlases[0].Rows;
                if (sum.ImageWidth > 0 && sum.ImageHeight > 0 && (sum.ImageWidth != expW || sum.ImageHeight != expH))
                    ctx.LogImportError($"[.animlib] 上游几何尺寸 {sum.ImageWidth}x{sum.ImageHeight} 与声明网格 {expW}x{expH} 不匹配 ({gp})。");
            }
        }

        private static Texture2D LoadAndValidateTexture(AssetImportContext ctx, string path, int expW, int expH, string label)
        {
            if (string.IsNullOrWhiteSpace(path) || !IsProjectAssetPath(path)) return null;
            ctx.DependsOnArtifact(path);
            Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex == null) { ctx.LogImportError($"[.animlib] 找不到 {label}：{path}"); return null; }
            if (expW > 0 && expH > 0 && (tex.width != expW || tex.height != expH))
                ctx.LogImportError($"[.animlib] {label} 实际尺寸 {tex.width}x{tex.height} 与声明 {expW}x{expH} 不一致 ({path})。");
            return tex;
        }
    }
}
