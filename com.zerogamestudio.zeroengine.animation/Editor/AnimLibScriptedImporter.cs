using System;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Editor
{
    /// <summary>
    /// 单真源 .animlib 导入器：
    /// 直接将 UTF-8 JSON (.animlib) 编译为只读 AnimLibraryAsset，校验 SHA-256、上游 Aseprite 几何与配对贴图尺寸。
    /// </summary>
    [ScriptedImporter(1, "animlib")]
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
            if (!AnimLibraryJsonParser.TryParse(rawJson, out AnimLibraryDef library, out string parseError))
            {
                ctx.LogImportError($"[.animlib] 校验失败 ({ctx.assetPath})：\n{parseError}");
                return;
            }

            ValidateUpstreamGeometryDependency(ctx, library);
            Texture2D diffuse = LoadAndValidateTexture(
                ctx,
                library.Atlas.DiffuseAssetPath,
                library.Atlas.CanvasWidth * library.Atlas.Columns,
                library.Atlas.CanvasHeight * library.Atlas.Rows,
                "主漫反射图集");

            var secondaryBindings = new AnimLibraryAsset.SecondaryTextureBinding[library.Atlas.SecondaryMaps.Count];
            for (int i = 0; i < library.Atlas.SecondaryMaps.Count; i++)
            {
                AnimSecondaryMapSpec spec = library.Atlas.SecondaryMaps[i];
                int expectedW = spec.Kind == AnimSecondaryMapKind.Palette
                    ? spec.ExpectedWidth
                    : (spec.ExpectedWidth > 0 ? spec.ExpectedWidth : library.Atlas.CanvasWidth * library.Atlas.Columns);
                int expectedH = spec.Kind == AnimSecondaryMapKind.Palette
                    ? spec.ExpectedHeight
                    : (spec.ExpectedHeight > 0 ? spec.ExpectedHeight : library.Atlas.CanvasHeight * library.Atlas.Rows);

                Texture2D secTex = LoadAndValidateTexture(ctx, spec.AssetPath, expectedW, expectedH, $"配对附加贴图({spec.Kind})");
                secondaryBindings[i] = new AnimLibraryAsset.SecondaryTextureBinding(spec.Kind, secTex, spec.AssetPath);
            }

            AnimLibraryAsset asset = ScriptableObject.CreateInstance<AnimLibraryAsset>();
            asset.name = library.LibraryId.Raw;
            asset.InitializeImportedData(
                library.LibraryId.Raw,
                library.SourceHash,
                library.SourceGeometryPath,
                rawJson,
                diffuse,
                secondaryBindings,
                library.Atlas.DiffuseAssetPath);

            ctx.AddObjectToAsset("AnimLibrary", asset);
            ctx.SetMainObject(asset);
        }

        internal static bool IsProjectAssetPath(string assetPath)
        {
            return !string.IsNullOrWhiteSpace(assetPath)
                && (assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
                    || assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase));
        }

        internal static string ResolvePhysicalPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                return string.Empty;
            }

            if (assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                UnityEditor.PackageManager.PackageInfo pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.resolvedPath) && !string.IsNullOrEmpty(pkgInfo.assetPath))
                {
                    string normalized = assetPath.Replace('\\', '/');
                    string prefix = pkgInfo.assetPath.Replace('\\', '/').TrimEnd('/');
                    if (normalized.Length > prefix.Length && normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                    {
                        string relative = normalized.Substring(prefix.Length + 1);
                        return Path.GetFullPath(Path.Combine(pkgInfo.resolvedPath, relative));
                    }

                    if (string.Equals(normalized, prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return Path.GetFullPath(pkgInfo.resolvedPath);
                    }
                }
            }

            return Path.GetFullPath(assetPath);
        }

        private static void ValidateUpstreamGeometryDependency(AssetImportContext ctx, AnimLibraryDef library)
        {
            string geomPath = library.SourceGeometryPath;
            if (string.IsNullOrWhiteSpace(geomPath))
            {
                return;
            }

            if (IsProjectAssetPath(geomPath))
            {
                ctx.DependsOnSourceAsset(geomPath);
            }

            string fullGeomPath = ResolvePhysicalPath(geomPath);
            if (string.IsNullOrEmpty(fullGeomPath) || !File.Exists(fullGeomPath))
            {
                ctx.LogImportError($"[.animlib] 声明的上游几何文件不存在：{geomPath}");
                return;
            }

            if (geomPath.EndsWith(".aseprite.json", StringComparison.OrdinalIgnoreCase)
                || geomPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                string geomText = File.ReadAllText(fullGeomPath);
                if (!AnimLibAsepriteGeometryParser.TryParse(geomText, out AsepriteGeometrySummary summary, out string err))
                {
                    ctx.LogImportError($"[.animlib] 上游几何文件解析失败 ({geomPath})：{err}");
                    return;
                }

                int expectedW = library.Atlas.CanvasWidth * library.Atlas.Columns;
                int expectedH = library.Atlas.CanvasHeight * library.Atlas.Rows;
                if (summary.ImageWidth > 0 && summary.ImageHeight > 0
                    && (summary.ImageWidth != expectedW || summary.ImageHeight != expectedH))
                {
                    ctx.LogImportError(
                        $"[.animlib] 上游几何尺寸 {summary.ImageWidth}x{summary.ImageHeight} 与声明网格 {expectedW}x{expectedH} 不匹配 ({geomPath})。");
                }
            }
        }

        private static Texture2D LoadAndValidateTexture(
            AssetImportContext ctx,
            string assetPath,
            int expectedWidth,
            int expectedHeight,
            string label)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                return null;
            }

            if (!IsProjectAssetPath(assetPath))
            {
                return null;
            }

            ctx.DependsOnArtifact(assetPath);
            Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (tex == null)
            {
                ctx.LogImportError($"[.animlib] 找不到 {label} 资产：{assetPath}");
                return null;
            }

            if (expectedWidth > 0 && expectedHeight > 0 && (tex.width != expectedWidth || tex.height != expectedHeight))
            {
                ctx.LogImportError(
                    $"[.animlib] {label} 实际尺寸 {tex.width}x{tex.height} 与声明网格 {expectedWidth}x{expectedHeight} 不一致 ({assetPath})。");
            }

            return tex;
        }
    }
}
