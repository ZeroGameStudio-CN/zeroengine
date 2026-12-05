using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.AssetBudget
{
    public static class AssetBudgetScanner
    {
        public static AssetBudgetReport Scan(AssetBudgetProfile profile)
        {
            if (profile == null)
                throw new ArgumentNullException(nameof(profile));

            var report = new AssetBudgetReport
            {
                profileName = profile.name,
                scannedAtUtc = DateTime.UtcNow.ToString("O"),
            };

            string[] roots = profile.includeRoots
                .Where(r => !string.IsNullOrWhiteSpace(r) && AssetDatabase.IsValidFolder(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (roots.Length == 0)
                return report;

            ScanTextures(profile, roots, report);
            ScanMeshes(profile, roots, report);
            ScanAudio(profile, roots, report);
            ScanFonts(profile, roots, report);

            foreach (var f in report.findings)
            {
                report.totalEstVramSavedBytes += Math.Max(0L, f.estVramSavedBytes);
                report.totalEstCpuRamSavedBytes += Math.Max(0L, f.estCpuRamSavedBytes);
                report.totalEstDiskSavedBytes += Math.Max(0L, f.estDiskSavedBytes);
            }
            report.findings.Sort((a, b) =>
                (b.estVramSavedBytes + b.estCpuRamSavedBytes + b.estDiskSavedBytes)
                .CompareTo(a.estVramSavedBytes + a.estCpuRamSavedBytes + a.estDiskSavedBytes));
            return report;
        }

        public static string FormatSummary(AssetBudgetReport report, int maxItems = 15)
        {
            if (report == null)
                return string.Empty;
            var sb = new StringBuilder();
            sb.AppendFormat(
                "AssetBudget[{0}] findings={1} estVRAM={2:F2}MiB estCPU={3:F2}MiB estDisk={4:F2}MiB",
                report.profileName,
                report.findings.Count,
                report.totalEstVramSavedBytes / 1048576.0,
                report.totalEstCpuRamSavedBytes / 1048576.0,
                report.totalEstDiskSavedBytes / 1048576.0);
            int limit = Math.Min(Math.Max(0, maxItems), report.findings.Count);
            for (int i = 0; i < limit; i++)
            {
                var f = report.findings[i];
                sb.AppendLine();
                sb.AppendFormat("  - [{0}] {1}: {2}", f.category, f.assetPath, f.detail);
            }
            return sb.ToString();
        }

        private static bool IsExcluded(AssetBudgetProfile profile, string path)
        {
            if (string.IsNullOrEmpty(path))
                return true;
            foreach (string token in profile.excludePathContains)
            {
                if (!string.IsNullOrEmpty(token) && path.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool MatchesAny(List<string> tokens, string path)
        {
            if (tokens == null)
                return false;
            foreach (string token in tokens)
            {
                if (!string.IsNullOrEmpty(token) && path.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static void ScanTextures(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsExcluded(profile, path))
                    continue;
                var importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null)
                    continue;
                report.scannedTextures++;

                // Never flag NormalMap textures for BC7/DXT1 conversion (Unity uses DXT5nm).
                bool isNormal = importer.textureType == TextureImporterType.NormalMap;
                importer.GetSourceTextureWidthAndHeight(out int w, out int h);
                var st = importer.GetPlatformTextureSettings("Standalone");
                int maxSz = (st != null && st.overridden) ? st.maxTextureSize : importer.maxTextureSize;
                int ew = w, eh = h;
                if (Math.Max(ew, eh) > maxSz && maxSz > 0)
                {
                    float s = (float)maxSz / Math.Max(ew, eh);
                    ew = Math.Max(1, Mathf.RoundToInt(ew * s));
                    eh = Math.Max(1, Mathf.RoundToInt(eh * s));
                }
                long rgbaBytes = (long)ew * eh * 4L;

                bool uncompressed = (st != null && st.overridden)
                    ? (st.textureCompression == TextureImporterCompression.Uncompressed || st.format == TextureImporterFormat.RGBA32)
                    : (importer.textureCompression == TextureImporterCompression.Uncompressed);

                if (!isNormal && uncompressed && rgbaBytes >= profile.maxUncompressedTextureBytes)
                {
                    bool isPoint = importer.filterMode == FilterMode.Point;
                    bool div4 = (ew % 4 == 0) && (eh % 4 == 0);
                    if (!(profile.skipPointFilteredTextures && isPoint) && (!profile.requireMultipleOfFourForBc7 || div4))
                    {
                        long savedVram = (rgbaBytes * 3L) / 4L;
                        report.findings.Add(new AssetBudgetFinding
                        {
                            assetPath = path,
                            category = BudgetCategory.TextureUncompressedRgba32,
                            severity = BudgetSeverity.Warning,
                            autoFixSafe = div4 && !isPoint,
                            estVramSavedBytes = savedVram,
                            estDiskSavedBytes = savedVram / 4L,
                            detail = $"{ew}x{eh} RGBA32 ({rgbaBytes / 1048576.0:F2} MiB VRAM, filter={importer.filterMode})",
                            recommendedAction = "Standalone 覆盖 BC7 + Android/iPhone 覆盖 ASTC 4x4 (CompressedHQ)",
                        });
                    }
                }

                if (profile.flagReadableTextures && importer.isReadable && !MatchesAny(profile.allowedReadableTextureContains, path))
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.TextureReadableCopy,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = false,
                        estCpuRamSavedBytes = uncompressed ? rgbaBytes : rgbaBytes / 4L,
                        detail = $"isReadable=true ({ew}x{eh})",
                        recommendedAction = "确认无脚本 CPU 读像素后关闭 Read/Write",
                    });
                }

                if (profile.flagSpriteMipmaps && importer.textureType == TextureImporterType.Sprite && importer.mipmapEnabled)
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.TextureSpriteMipmap,
                        severity = BudgetSeverity.Info,
                        autoFixSafe = true,
                        estVramSavedBytes = (uncompressed ? rgbaBytes : rgbaBytes / 4L) / 3L,
                        detail = $"2D Sprite 开启了 mipmapEnabled ({ew}x{eh})",
                        recommendedAction = "关闭 2D Sprite Mipmap（省 33% 显存）",
                    });
                }
            }
        }

        private static void ScanMeshes(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            foreach (string guid in AssetDatabase.FindAssets("t:Mesh", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || IsExcluded(profile, path))
                    continue;
                string full = Path.GetFullPath(Path.Combine(projectRoot, path));
                if (!File.Exists(full))
                    continue;
                long fileBytes = new FileInfo(full).Length;
                if (fileBytes < profile.minMeshAssetBytes)
                    continue;
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (!mesh || mesh.vertexCount <= 0)
                    continue;
                report.scannedMeshes++;

                var so = new SerializedObject(mesh);
                bool readable = so.FindProperty("m_IsReadable")?.boolValue ?? mesh.isReadable;
                int comp = so.FindProperty("m_MeshCompression")?.intValue ?? 0;

                bool readableIssue = profile.flagReadableMeshes && readable && !MatchesAny(profile.allowedReadableMeshContains, path);
                bool compIssue = profile.flagUncompressedMeshes && comp < 2;
                bool wideBounds = mesh.bounds.size.magnitude > 100f;
                if (readableIssue || compIssue)
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.MeshReadableOrUncompressed,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = compIssue && !wideBounds,
                        estCpuRamSavedBytes = readableIssue ? fileBytes / 2L : 0L,
                        estDiskSavedBytes = (compIssue && !wideBounds) ? fileBytes / 3L : 0L,
                        detail = $"verts={mesh.vertexCount}, m_IsReadable={readable}, m_MeshCompression={comp}, span={mesh.bounds.size.magnitude:F1}",
                        recommendedAction = (compIssue && !wideBounds)
                            ? "自动安全修复可开启 m_MeshCompression=Medium(2)；确认无 MeshCollider 后再关闭 m_IsReadable"
                            : (wideBounds
                                ? "跨度 >100 单位避免 Medium 量化伤细线；确认无 MeshCollider 后仅改 YAML m_IsReadable=0"
                                : "确认无 MeshCollider/脚本读写后仅改 YAML m_IsReadable=0"),
                    });
                }
            }
        }

        private static void ScanAudio(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:AudioClip", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsExcluded(profile, path) || MatchesAny(profile.allowedDecompressAudioContains, path))
                    continue;
                var importer = AssetImporter.GetAtPath(path) as AudioImporter;
                if (importer == null)
                    continue;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (!clip)
                    continue;
                report.scannedAudioClips++;

                var effective = importer.ContainsSampleSettingsOverride("Standalone")
                    ? importer.GetOverrideSampleSettings("Standalone")
                    : importer.defaultSampleSettings;
                if (effective.loadType == AudioClipLoadType.DecompressOnLoad && clip.length >= profile.maxDecompressOnLoadSeconds)
                {
                    long pcmBytes = (long)clip.samples * clip.channels * 2L;
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.AudioLongDecompressOnLoad,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = true,
                        estCpuRamSavedBytes = (pcmBytes * 7L) / 8L,
                        detail = $"len={clip.length:F2}s, {clip.frequency}Hz ch={clip.channels}, PCM={pcmBytes / 1048576.0:F2} MiB",
                        recommendedAction = "切换为 CompressedInMemory 减少解码常驻 PCM 内存",
                    });
                }
            }
        }

        private static void ScanFonts(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            foreach (string guid in AssetDatabase.FindAssets("t:Font", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                string ext = Path.GetExtension(path);
                if (!ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase))
                    continue;
                string full = Path.GetFullPath(Path.Combine(projectRoot, path));
                if (!File.Exists(full))
                    continue;
                report.scannedFonts++;
                long bytes = new FileInfo(full).Length;
                if (bytes > profile.maxFontBinaryBytes)
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.FontLargeCollection,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = false,
                        estDiskSavedBytes = bytes / 2L,
                        detail = $"{bytes / 1048576.0:F2} MiB 字体二进制",
                        recommendedAction = "按项目文本与安全字集做 retain_gids=True 子集化",
                    });
                }
            }
        }
    }
}
