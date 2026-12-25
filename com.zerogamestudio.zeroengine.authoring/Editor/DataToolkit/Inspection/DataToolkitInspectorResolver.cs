using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor
{
    public enum DataToolkitInspectorKind
    {
        None = 0,
        Custom = 1,
        SafeSerialized = 2,
        LazyPreview = 3,
        SafeSummary = 4,
        LargeAssetDeferred = 5,
        FullComposite = 6
    }

    public readonly struct DataToolkitInspectorResolution
    {
        public DataToolkitInspectorResolution(
            DataToolkitInspectorKind kind,
            DataToolkitInspectorCoverageLevel coverageLevel,
            string modeLabel,
            string reason,
            IDataToolkitAssetInspectorProvider customProvider,
            DataToolkitSafeInspectorRule safeRule,
            long fileSizeBytes)
        {
            Kind = kind;
            CoverageLevel = coverageLevel;
            ModeLabel = modeLabel ?? string.Empty;
            Reason = reason ?? string.Empty;
            CustomProvider = customProvider;
            SafeRule = safeRule;
            FileSizeBytes = fileSizeBytes;
        }

        public DataToolkitInspectorKind Kind { get; }
        public DataToolkitInspectorCoverageLevel CoverageLevel { get; }
        public string ModeLabel { get; }
        public string Reason { get; }
        public IDataToolkitAssetInspectorProvider CustomProvider { get; }
        public DataToolkitSafeInspectorRule SafeRule { get; }
        public long FileSizeBytes { get; }
        public bool CanPromoteToFullInspector =>
            Kind == DataToolkitInspectorKind.SafeSerialized ||
            Kind == DataToolkitInspectorKind.LazyPreview ||
            Kind == DataToolkitInspectorKind.SafeSummary ||
            Kind == DataToolkitInspectorKind.LargeAssetDeferred;
    }

    /// <summary>
    /// Single authoritative inspector resolution engine shared by runtime inspection
    /// and <see cref="DataToolkitDiagnosticsService"/> so coverage reports never drift from runtime behavior.
    /// </summary>
    public static class DataToolkitInspectorResolver
    {
        public const long LargeAssetInspectorThresholdBytes = 512L * 1024L;

        public static DataToolkitInspectorResolution ResolveForRuntime(
            DataToolkitContext context,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> orderedProviders,
            Object asset,
            string assetPath,
            bool allowFullInspectorOverride)
        {
            if (context == null || asset == null)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.None,
                    DataToolkitInspectorCoverageLevel.Unsupported,
                    "未选中",
                    "No asset is selected.",
                    null,
                    null,
                    0L);
            }

            string resolvedPath = !string.IsNullOrEmpty(assetPath) ? assetPath : AssetDatabase.GetAssetPath(asset);
            long sizeBytes = GetAssetFileSize(resolvedPath);

            var customProvider = FindCustomProvider(context, orderedProviders, asset);
            if (customProvider != null)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.Custom,
                    DataToolkitInspectorCoverageLevel.FirstClass,
                    "专用检查器",
                    $"Custom provider: {customProvider.GetType().Name}",
                    customProvider,
                    null,
                    sizeBytes);
            }

            if (!allowFullInspectorOverride)
            {
                var safeRule = context.Settings.SafeInspectorRules
                    .FirstOrDefault(candidate => candidate != null && candidate.Matches(asset.GetType()));
                if (safeRule != null)
                {
                    return new DataToolkitInspectorResolution(
                        DataToolkitInspectorKind.SafeSerialized,
                        DataToolkitInspectorCoverageLevel.SafePreview,
                        "安全过滤",
                        "Safe inspector rule matches this type.",
                        null,
                        safeRule,
                        sizeBytes);
                }

                if (context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.LazyPreview)
                {
                    return new DataToolkitInspectorResolution(
                        DataToolkitInspectorKind.LazyPreview,
                        DataToolkitInspectorCoverageLevel.SafePreview,
                        "延迟预览",
                        $"Default inspector mode: {context.Settings.DefaultInspectorMode}",
                        null,
                        null,
                        sizeBytes);
                }

                if (context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.SafeSummary)
                {
                    return new DataToolkitInspectorResolution(
                        DataToolkitInspectorKind.SafeSummary,
                        DataToolkitInspectorCoverageLevel.SafePreview,
                        "安全摘要",
                        $"Default inspector mode: {context.Settings.DefaultInspectorMode}",
                        null,
                        null,
                        sizeBytes);
                }

                if (sizeBytes > LargeAssetInspectorThresholdBytes)
                {
                    return new DataToolkitInspectorResolution(
                        DataToolkitInspectorKind.LargeAssetDeferred,
                        DataToolkitInspectorCoverageLevel.SafePreview,
                        "大资产延迟",
                        $"Asset exceeds {FormatByteSize(LargeAssetInspectorThresholdBytes)}; full inspector deferred.",
                        null,
                        null,
                        sizeBytes);
                }
            }

            return new DataToolkitInspectorResolution(
                DataToolkitInspectorKind.FullComposite,
                DataToolkitInspectorCoverageLevel.NativeInspectorFallback,
                "完整检查器",
                "Default inspector mode: FullInspector; Unity native inspector will be used when no custom provider matched.",
                null,
                null,
                sizeBytes);
        }

        public static DataToolkitInspectorResolution ResolveForDiagnostics(
            DataToolkitContext context,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> orderedProviders,
            int assetCount,
            Object sampleAsset,
            string samplePath)
        {
            if (assetCount == 0)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.None,
                    DataToolkitInspectorCoverageLevel.NoAssets,
                    "无资产",
                    "No asset was found in the active search roots.",
                    null,
                    null,
                    0L);
            }

            if (sampleAsset == null)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.None,
                    DataToolkitInspectorCoverageLevel.Unsupported,
                    "无法加载",
                    "Asset paths were found, but no sample asset could be loaded for this type.",
                    null,
                    null,
                    0L);
            }

            // Diagnostics evaluates default mode & rules (ignoring single-asset >512 KiB size threshold).
            var customProvider = FindCustomProvider(context, orderedProviders, sampleAsset);
            if (customProvider != null)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.Custom,
                    DataToolkitInspectorCoverageLevel.FirstClass,
                    "专用检查器",
                    $"Custom provider: {customProvider.GetType().Name}",
                    customProvider,
                    null,
                    GetAssetFileSize(samplePath));
            }

            var safeRule = context.Settings.SafeInspectorRules
                .FirstOrDefault(candidate => candidate != null && candidate.Matches(sampleAsset.GetType()));
            if (safeRule != null)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.SafeSerialized,
                    DataToolkitInspectorCoverageLevel.SafePreview,
                    "安全过滤",
                    "Safe inspector rule matches this type.",
                    null,
                    safeRule,
                    GetAssetFileSize(samplePath));
            }

            if (context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.SafeSummary ||
                context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.LazyPreview)
            {
                return new DataToolkitInspectorResolution(
                    context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.LazyPreview
                        ? DataToolkitInspectorKind.LazyPreview
                        : DataToolkitInspectorKind.SafeSummary,
                    DataToolkitInspectorCoverageLevel.SafePreview,
                    context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.LazyPreview ? "延迟预览" : "安全摘要",
                    $"Default inspector mode: {context.Settings.DefaultInspectorMode}",
                    null,
                    null,
                    GetAssetFileSize(samplePath));
            }

            if (context.Settings.DefaultInspectorMode == DataToolkitDefaultInspectorMode.FullInspector)
            {
                return new DataToolkitInspectorResolution(
                    DataToolkitInspectorKind.FullComposite,
                    DataToolkitInspectorCoverageLevel.NativeInspectorFallback,
                    "完整检查器",
                    "Default inspector mode: FullInspector; Unity native inspector will be used when no custom provider matched.",
                    null,
                    null,
                    GetAssetFileSize(samplePath));
            }

            return new DataToolkitInspectorResolution(
                DataToolkitInspectorKind.FullComposite,
                DataToolkitInspectorCoverageLevel.RawOdinFallback,
                "Odin 回退",
                "No custom provider or safe preview rule matched; raw Odin fallback will be used.",
                null,
                null,
                GetAssetFileSize(samplePath));
        }

        public static IDataToolkitAssetInspectorProvider FindCustomProvider(
            DataToolkitContext context,
            IReadOnlyList<IDataToolkitAssetInspectorProvider> providers,
            Object asset)
        {
            if (asset == null || providers == null)
                return null;

            for (int i = 0; i < providers.Count; i++)
            {
                var provider = providers[i];
                if (provider == null)
                    continue;
                try
                {
                    if (provider.CanInspect(context, asset))
                        return provider;
                }
                catch (Exception exception)
                {
                    DataToolkitGuiUtility.RethrowIfExitGui(exception);
                    Debug.LogException(exception);
                }
            }

            return null;
        }

        public static long GetAssetFileSize(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return 0L;
            try
            {
                return File.Exists(assetPath) ? new FileInfo(assetPath).Length : 0L;
            }
            catch (Exception)
            {
                return 0L;
            }
        }

        public static string FormatByteSize(long bytes)
        {
            if (bytes <= 0L)
                return "0 KB";
            if (bytes < 1024L * 1024L)
                return $"{Mathf.CeilToInt(bytes / 1024f)} KB";
            return $"{bytes / (1024f * 1024f):0.0} MB";
        }
    }
}
