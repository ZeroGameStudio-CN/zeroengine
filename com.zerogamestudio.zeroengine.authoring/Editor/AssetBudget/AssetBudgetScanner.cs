using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.AssetBudget
{
    public static class AssetBudgetScanner
    {
        private const string UrpLitShaderName = "Universal Render Pipeline/Lit";
        private const string ProjectSettingsAssetPath = "ProjectSettings/ProjectSettings.asset";
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");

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

            if (roots.Length > 0)
            {
                ScanTextures(profile, roots, report);
                ScanMeshes(profile, roots, report);
                ScanAudio(profile, roots, report);
                ScanFonts(profile, roots, report);
                ScanTmpDynamicFonts(profile, roots, report);
                if (profile.flagDeadUrpLitEmission)
                    ScanMaterials(profile, roots, report);
                if (profile.flagUrpUnusedTerrainHoles || profile.flagUrpReflectionProbeFeatures)
                    ScanUrpPipelineAssets(profile, roots, report);
            }

            if (profile.flagRedundantWindowsDx12 || profile.flagIl2CppNotOptimizeSize)
                ScanBuildSettings(profile, report);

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

                bool isPointFilter = importer.filterMode == FilterMode.Point;
                bool isDiv4 = (ew % 4 == 0) && (eh % 4 == 0);
                if (profile.flagNpotRgba32Fallback &&
                    !isNormal &&
                    !isPointFilter &&
                    !isDiv4 &&
                    rgbaBytes >= profile.maxUncompressedTextureBytes)
                {
                    long savedVram = (rgbaBytes * 3L) / 4L;
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.TextureNpotRgba32Fallback,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = false,
                        estVramSavedBytes = savedVram,
                        estDiskSavedBytes = savedVram / 4L,
                        detail = $"非 Point 贴图有效尺寸 {ew}x{eh}（源 {w}x{h}）非 4 倍数，将静默回退 RGBA32",
                        recommendedAction = importer.spriteImportMode == SpriteImportMode.Multiple
                            ? "在 PNG 顶部（y=0）补齐 1-3 行透明像素使有效尺寸为 4 倍数（保持左下角 Sprite rect 不变）"
                            : "将贴图源尺寸调整为 4 倍数以启用 BC7 / ASTC 4x4 压缩",
                    });
                }

                bool isLightmapExr = path.EndsWith(".exr", StringComparison.OrdinalIgnoreCase) &&
                    (importer.textureType == TextureImporterType.Lightmap ||
                     Path.GetFileNameWithoutExtension(path).IndexOf("lightmap", StringComparison.OrdinalIgnoreCase) >= 0);
                if (profile.flagLightmapExrMipmaps &&
                    isLightmapExr &&
                    (importer.mipmapEnabled || importer.streamingMipmaps || !importer.ignoreMipmapLimit))
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.LightmapExrMipmap,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = true,
                        estVramSavedBytes = rgbaBytes / 4L,
                        estDiskSavedBytes = rgbaBytes / 4L,
                        detail = $"Lightmap EXR 标记异常（mipmap={importer.mipmapEnabled}, streaming={importer.streamingMipmaps}, ignoreMipmapLimit={importer.ignoreMipmapLimit}）",
                        recommendedAction = "关闭 mipmapEnabled/streamingMipmaps 并启用 ignoreMipmapLimit（防 UV 溢色并省 ~25% 显存）",
                    });
                }

                if (profile.flagPbrColorSpaceMismatch && !isLightmapExr)
                {
                    string stem = Path.GetFileNameWithoutExtension(path);
                    if (AssetIntakeRules.IsPbrNormalStem(stem) && importer.textureType != TextureImporterType.NormalMap)
                    {
                        report.findings.Add(new AssetBudgetFinding
                        {
                            assetPath = path,
                            category = BudgetCategory.PbrTextureColorSpaceMismatch,
                            severity = BudgetSeverity.Error,
                            autoFixSafe = true,
                            detail = $"法线贴图命名但 textureType={importer.textureType}（应为 NormalMap）",
                            recommendedAction = "将 textureType 设为 NormalMap",
                        });
                    }
                    else if (AssetIntakeRules.IsPbrLinearMaskStem(stem) && importer.sRGBTexture)
                    {
                        report.findings.Add(new AssetBudgetFinding
                        {
                            assetPath = path,
                            category = BudgetCategory.PbrTextureColorSpaceMismatch,
                            severity = BudgetSeverity.Error,
                            autoFixSafe = true,
                            detail = "线性 PBR 通道贴图（ORM/Mask/Roughness/Metallic/AO）误开启 sRGBTexture",
                            recommendedAction = "关闭 sRGBTexture（改用线性采样）",
                        });
                    }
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
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            foreach (string guid in AssetDatabase.FindAssets("t:AudioClip", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsExcluded(profile, path))
                    continue;
                var importer = AssetImporter.GetAtPath(path) as AudioImporter;
                if (importer == null)
                    continue;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (!clip)
                    continue;
                report.scannedAudioClips++;

                if (profile.flagAudioMonoNormalizeTrap &&
                    importer.forceToMono &&
                    AssetBudgetFixer.IsAudioNormalizeEnabled(importer))
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.AudioMonoNormalizeTrap,
                        severity = BudgetSeverity.Error,
                        autoFixSafe = true,
                        detail = "forceToMono=true 同时启用了 normalize=true（触发 0 dBFS +3..+9 dB 峰值爆音）",
                        recommendedAction = "关闭 AudioImporter 的 normalize（保留 forceToMono）",
                    });
                }

                if (profile.flagAudioMonoPhaseLoss &&
                    importer.forceToMono &&
                    path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    string fullWav = Path.GetFullPath(Path.Combine(projectRoot, path));
                    float? lossDb = AudioPhaseAnalyzer.MeasureWavMonoPhaseLossDb(fullWav);
                    if (lossDb.HasValue && lossDb.Value > profile.maxAudioMonoPhaseLossDb)
                    {
                        report.findings.Add(new AssetBudgetFinding
                        {
                            assetPath = path,
                            category = BudgetCategory.AudioMonoPhaseLoss,
                            severity = BudgetSeverity.Error,
                            autoFixSafe = false,
                            detail = $"立体声 WAV 强制单声道相位抵消损失 {lossDb.Value:F2} dB（阈值 {profile.maxAudioMonoPhaseLossDb:F1} dB）",
                            recommendedAction = "关闭 forceToMono 保留立体声，避免相位抵消发虚",
                        });
                    }
                }

                if (MatchesAny(profile.allowedDecompressAudioContains, path))
                    continue;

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
                        recommendedAction = "使用静态字集图集（并清理源字体依赖）或按项目文本与安全字集做 retain_gids=True 子集化",
                    });
                }
            }
        }

        private static void ScanTmpDynamicFonts(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            if (profile.maxDynamicTmpFontAssetBytes <= 0)
                return;

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            foreach (string guid in AssetDatabase.FindAssets("t:TMP_FontAsset", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || IsExcluded(profile, path))
                    continue;
                string full = Path.GetFullPath(Path.Combine(projectRoot, path));
                if (!File.Exists(full))
                    continue;
                long bytes = new FileInfo(full).Length;
                if (bytes <= profile.maxDynamicTmpFontAssetBytes)
                    continue;

                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset == null)
                    continue;
                using var so = new SerializedObject(asset);
                var popMode = so.FindProperty("m_AtlasPopulationMode");
                if (popMode == null || popMode.intValue != 1) // 1 == AtlasPopulationMode.Dynamic
                    continue;

                report.findings.Add(new AssetBudgetFinding
                {
                    assetPath = path,
                    category = BudgetCategory.TmpDynamicFontDiskBudget,
                    severity = BudgetSeverity.Warning,
                    autoFixSafe = false,
                    estDiskSavedBytes = Math.Max(0L, bytes - (1024L * 1024L)),
                    detail = $"动态 TMP 字体资产体积 {bytes / 1048576.0:F2} MiB 超过预算 {profile.maxDynamicTmpFontAssetBytes / 1048576.0:F2} MiB",
                    recommendedAction = "使用 ClearFontAssetData(true) + PruneUnusedAtlasTextures 清理动态缓存并控制页尺寸为 1024x1024",
                });
            }
        }

        private static void ScanMaterials(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:Material", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) || IsExcluded(profile, path))
                    continue;
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null || mat.shader == null)
                    continue;
                report.scannedMaterials++;

                if (!string.Equals(mat.shader.name, UrpLitShaderName, StringComparison.Ordinal))
                    continue;
                if (!mat.IsKeywordEnabled("_EMISSION"))
                    continue;

                Texture emissionMap = mat.HasProperty(EmissionMapId) ? mat.GetTexture(EmissionMapId) : null;
                Color emissionColor = mat.HasProperty(EmissionColorId) ? mat.GetColor(EmissionColorId) : Color.black;
                if (emissionMap != null || emissionColor.maxColorComponent > 0.0001f)
                    continue;

                report.findings.Add(new AssetBudgetFinding
                {
                    assetPath = path,
                    category = BudgetCategory.MaterialDeadEmission,
                    severity = BudgetSeverity.Warning,
                    autoFixSafe = true,
                    estDiskSavedBytes = 4L * 1024L,
                    detail = $"URP/Lit 启用死 _EMISSION 关键词（黑色自发光且无 EmissionMap，giFlags={mat.globalIlluminationFlags}）",
                    recommendedAction = "禁用 _EMISSION 并同步设置 globalIlluminationFlags = EmissiveIsBlack (m_LightmapFlags=4)",
                });
            }
        }

        private static void ScanUrpPipelineAssets(AssetBudgetProfile profile, string[] roots, AssetBudgetReport report)
        {
            bool hasTerrainData = profile.flagUrpUnusedTerrainHoles &&
                                  AssetDatabase.FindAssets("t:TerrainData").Length > 0;

            foreach (string guid in AssetDatabase.FindAssets("t:RenderPipelineAsset", roots))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || IsExcluded(profile, path))
                    continue;
                var asset = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(path);
                if (asset == null)
                    continue;
                report.scannedPipelineAssets++;

                using var so = new SerializedObject(asset);
                var issues = new List<string>();
                if (profile.flagUrpUnusedTerrainHoles && !hasTerrainData)
                {
                    var terrainHoles = so.FindProperty("m_SupportsTerrainHoles");
                    if (terrainHoles != null && terrainHoles.boolValue)
                        issues.Add("m_SupportsTerrainHoles=1");
                }

                if (profile.flagUrpReflectionProbeFeatures)
                {
                    var probeBlend = so.FindProperty("m_ReflectionProbeBlending");
                    if (probeBlend != null && probeBlend.boolValue)
                        issues.Add("m_ReflectionProbeBlending=1");
                    var probeBox = so.FindProperty("m_ReflectionProbeBoxProjection");
                    if (probeBox != null && probeBox.boolValue)
                        issues.Add("m_ReflectionProbeBoxProjection=1");
                }

                if (issues.Count > 0)
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = path,
                        category = BudgetCategory.UrpUnusedPipelineFeatures,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = true,
                        estDiskSavedBytes = 2L * 1024L * 1024L,
                        detail = "URP 管线启用冗余变体开关：" + string.Join(", ", issues),
                        recommendedAction = "关闭未使用的 TerrainHoles / ReflectionProbeBlending / ReflectionProbeBoxProjection 以削减 URP/Lit 变体",
                    });
                }
            }
        }

        private static void ScanBuildSettings(AssetBudgetProfile profile, AssetBudgetReport report)
        {
            if (profile.flagRedundantWindowsDx12)
            {
                bool autoApi = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64);
                var apis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64) ?? Array.Empty<GraphicsDeviceType>();
                bool hasDx11 = Array.IndexOf(apis, GraphicsDeviceType.Direct3D11) >= 0;
                bool hasDx12 = Array.IndexOf(apis, GraphicsDeviceType.Direct3D12) >= 0;
                if (autoApi || (hasDx11 && hasDx12))
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = ProjectSettingsAssetPath,
                        category = BudgetCategory.BuildGraphicsApiRedundantDx12,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = true,
                        estDiskSavedBytes = 24L * 1024L * 1024L,
                        estCpuRamSavedBytes = 20L * 1024L * 1024L,
                        detail = $"Windows Standalone Graphics APIs 包含冗余 DX12（auto={autoApi}, apis={string.Join(",", apis)}）",
                        recommendedAction = "Windows Standalone 仅保留 Direct3D11（裁减 DX12 Shader 字节码与 D3D12Core.dll，构建编译近乎提速一倍）",
                    });
                }
            }

            if (profile.flagIl2CppNotOptimizeSize)
            {
                var codeGen = PlayerSettings.GetIl2CppCodeGeneration(NamedBuildTarget.Standalone);
                if (codeGen != Il2CppCodeGeneration.OptimizeSize)
                {
                    report.findings.Add(new AssetBudgetFinding
                    {
                        assetPath = ProjectSettingsAssetPath,
                        category = BudgetCategory.BuildIl2CppNotOptimizeSize,
                        severity = BudgetSeverity.Warning,
                        autoFixSafe = true,
                        estDiskSavedBytes = 12L * 1024L * 1024L,
                        detail = $"Standalone IL2CPP CodeGeneration={codeGen}（非 OptimizeSize）",
                        recommendedAction = "将 Standalone IL2CPP Code Generation 切换为 OptimizeSize 减小 GameAssembly.dll 体积",
                    });
                }
            }
        }
    }
}
