using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace ZeroEngine.CI
{
    /// <summary>
    /// Fail-closed CI read-only asset hygiene guard (reusable across Unity/ZeroEngine projects).
    /// Active ONLY when Application.isBatchMode and ZGS_CI_QUALITY_GATE_READONLY=1:
    /// 1) Snapshots Dynamic TMP_FontAsset structural/material/fallback config at session start via reflection
    ///    (zero hard TMP dependency) and blocks OnWillSaveAssets persistence ONLY when proven confined to
    ///    runtime dynamic glyph-cache writes.
    /// 2) Snapshots ProjectSettings/QualitySettings.asset serialized + on-disk baseline and clears Unity's
    ///    dirty flag at test/layer boundaries ONLY when live serialized state and on-disk bytes strictly equal baseline.
    /// </summary>
    public sealed class CiReadOnlyAssetHygieneGuard : AssetModificationProcessor
    {
        public const string ReadOnlyEnvVar = "ZGS_CI_QUALITY_GATE_READONLY";
        private const string QualitySettingsAssetPath = "ProjectSettings/QualitySettings.asset";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private sealed class TmpFontBaseline
        {
            public string AssetPath;
            public string DiskSha256;
            public string StructuralFingerprint;
        }

        private static bool sessionActive;
        private static string projectRoot;
        private static string qualityDiskSha256;
        private static string qualitySerializedFingerprint;
        private static readonly Dictionary<string, TmpFontBaseline> TmpBaselines =
            new Dictionary<string, TmpFontBaseline>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> BlockedTmpDynamicSaves = new List<string>();
        private static readonly List<string> HygieneViolations = new List<string>();
        private static readonly List<string> QualitySettingsViolations = new List<string>();
        private static int clearedNoOpQualityDirtyCount;

        public static bool ShouldEngage(bool isBatchMode, string envValue)
        {
            return isBatchMode && string.Equals(envValue?.Trim(), "1", StringComparison.Ordinal);
        }

        public static void BeginSession(bool forceForTests = false)
        {
            EndSession();
            if (!forceForTests && !ShouldEngage(Application.isBatchMode, Environment.GetEnvironmentVariable(ReadOnlyEnvVar)))
                return;

            projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            sessionActive = true;

            CaptureQualitySettingsBaseline();
            CaptureDynamicTmpFontBaselines();
            Debug.Log(
                $"[ZeroEngine.CI][Hygiene] Session armed (dynamicTmpFonts={TmpBaselines.Count}, qualityBaseline={!string.IsNullOrEmpty(qualitySerializedFingerprint)}).");
        }

        public static void EndSession()
        {
            sessionActive = false;
            projectRoot = null;
            qualityDiskSha256 = null;
            qualitySerializedFingerprint = null;
            TmpBaselines.Clear();
            BlockedTmpDynamicSaves.Clear();
            HygieneViolations.Clear();
            QualitySettingsViolations.Clear();
            clearedNoOpQualityDirtyCount = 0;
        }

        private sealed class IsolatedTestSessionScope : IDisposable
        {
            private readonly bool prevActive;
            private readonly string prevRoot;
            private readonly string prevQualityDisk;
            private readonly string prevQualityFp;
            private readonly Dictionary<string, TmpFontBaseline> prevTmpBaselines;
            private readonly List<string> prevBlockedTmp;
            private readonly List<string> prevViolations;
            private readonly List<string> prevQualityViolations;
            private readonly int prevClearedQualityCount;
            private bool disposed;

            public IsolatedTestSessionScope()
            {
                prevActive = sessionActive;
                prevRoot = projectRoot;
                prevQualityDisk = qualityDiskSha256;
                prevQualityFp = qualitySerializedFingerprint;
                prevTmpBaselines = new Dictionary<string, TmpFontBaseline>(TmpBaselines, StringComparer.OrdinalIgnoreCase);
                prevBlockedTmp = new List<string>(BlockedTmpDynamicSaves);
                prevViolations = new List<string>(HygieneViolations);
                prevQualityViolations = new List<string>(QualitySettingsViolations);
                prevClearedQualityCount = clearedNoOpQualityDirtyCount;
                EndSession();
            }

            public void Dispose()
            {
                if (disposed)
                    return;
                disposed = true;
                EndSession();
                sessionActive = prevActive;
                projectRoot = prevRoot;
                qualityDiskSha256 = prevQualityDisk;
                qualitySerializedFingerprint = prevQualityFp;
                foreach (KeyValuePair<string, TmpFontBaseline> kv in prevTmpBaselines)
                    TmpBaselines[kv.Key] = kv.Value;
                BlockedTmpDynamicSaves.AddRange(prevBlockedTmp);
                HygieneViolations.AddRange(prevViolations);
                QualitySettingsViolations.AddRange(prevQualityViolations);
                clearedNoOpQualityDirtyCount = prevClearedQualityCount;
            }
        }

        /// <summary>
        /// Snapshots and isolates any active outer CI hygiene session so unit tests exercising
        /// BeginSession/EndSession never disarm a live quality-gate run.
        /// </summary>
        public static IDisposable PushIsolatedTestSession()
        {
            return new IsolatedTestSessionScope();
        }

        public static Dictionary<string, object> BuildAuditReport()
        {
            return new Dictionary<string, object>
            {
                ["active"] = sessionActive,
                ["baselinedDynamicTmpFontCount"] = TmpBaselines.Count,
                ["blockedTmpDynamicSaveCount"] = BlockedTmpDynamicSaves.Count,
                ["blockedTmpDynamicSaves"] = BlockedTmpDynamicSaves.Distinct(StringComparer.OrdinalIgnoreCase).Take(32).ToList(),
                ["clearedNoOpQualityDirtyCount"] = clearedNoOpQualityDirtyCount,
                ["qualitySettingsViolations"] = QualitySettingsViolations.Take(32).ToList(),
                ["violations"] = HygieneViolations.Take(32).ToList(),
            };
        }

        public static bool AuditAndClearCleanQualitySettings(string contextLabel)
        {
            if (!sessionActive || string.IsNullOrEmpty(qualitySerializedFingerprint))
                return false;

            UnityEngine.Object qs = LoadQualitySettingsObject();
            if (qs == null || !EditorUtility.IsDirty(qs))
                return false;

            string liveFp = ComputeSerializedFingerprint(qs);
            string liveDisk = ComputeFileSha256(ToFullPath(QualitySettingsAssetPath));
            if (string.Equals(liveFp, qualitySerializedFingerprint, StringComparison.Ordinal)
                && string.Equals(liveDisk, qualityDiskSha256, StringComparison.Ordinal))
            {
                EditorUtility.ClearDirty(qs);
                clearedNoOpQualityDirtyCount++;
                return true;
            }

            string tag = string.IsNullOrWhiteSpace(contextLabel) ? "<unknown>" : contextLabel;
            string reason = !string.Equals(liveDisk, qualityDiskSha256, StringComparison.Ordinal)
                ? $"disk_modified@{tag}"
                : $"serialized_state_mutated@{tag}";
            if (QualitySettingsViolations.Count < 64 && !QualitySettingsViolations.Contains(reason))
            {
                QualitySettingsViolations.Add(reason);
                Debug.LogWarning($"[ZeroEngine.CI][Hygiene] QualitySettings mutation detected (kept dirty): {reason}");
            }
            return false;
        }

        public static bool ClearStartupDirtyQualitySettings(bool isBatchMode)
        {
            if (!isBatchMode)
                return false;
            UnityEngine.Object qs = LoadQualitySettingsObject();
            if (qs == null || !EditorUtility.IsDirty(qs))
                return false;
            EditorUtility.ClearDirty(qs);
            Debug.Log("[ZeroEngine.CI][Hygiene] Cleared startup-dirty ProjectSettings/QualitySettings.asset before EditMode layers.");
            return true;
        }

        public static string[] FilterPathsForSave(string[] paths)
        {
            if (!sessionActive || paths == null || paths.Length == 0)
                return paths;

            AuditAndClearCleanQualitySettings("OnWillSaveAssets");

            List<string> kept = null;
            for (int i = 0; i < paths.Length; i++)
            {
                string raw = paths[i];
                string norm = NormalizeAssetPath(raw);
                if (!string.IsNullOrEmpty(norm) && TmpBaselines.TryGetValue(norm, out TmpFontBaseline baseline))
                {
                    if (TryBlockDynamicTmpGlyphCacheSave(norm, baseline, out string violation))
                    {
                        if (kept == null)
                        {
                            kept = new List<string>(paths.Length);
                            for (int j = 0; j < i; j++)
                                kept.Add(paths[j]);
                        }
                        if (BlockedTmpDynamicSaves.Count < 128)
                            BlockedTmpDynamicSaves.Add(norm);
                        continue;
                    }
                    if (!string.IsNullOrEmpty(violation) && HygieneViolations.Count < 64)
                    {
                        HygieneViolations.Add(violation);
                        Debug.LogWarning($"[ZeroEngine.CI][Hygiene] Allowing save (fail-closed) for {norm}: {violation}");
                    }
                }
                kept?.Add(raw);
            }

            return kept != null ? kept.ToArray() : paths;
        }

        private static string[] OnWillSaveAssets(string[] paths)
        {
            return FilterPathsForSave(paths);
        }

        private static bool TryBlockDynamicTmpGlyphCacheSave(string assetPath, TmpFontBaseline baseline, out string violation)
        {
            violation = null;
            Type tmpType = ResolveTmpFontAssetType();
            if (tmpType == null)
            {
                violation = "tmp_type_unavailable";
                return false;
            }

            UnityEngine.Object fontAsset = AssetDatabase.LoadAssetAtPath(assetPath, tmpType);
            if (fontAsset == null)
            {
                violation = "tmp_asset_missing";
                return false;
            }

            string liveDisk = ComputeFileSha256(ToFullPath(assetPath));
            if (!string.Equals(liveDisk, baseline.DiskSha256, StringComparison.Ordinal))
            {
                violation = "tmp_disk_bytes_already_changed";
                return false;
            }

            if (!IsDynamicTmpFontAsset(fontAsset, tmpType))
            {
                violation = "tmp_population_mode_changed";
                return false;
            }

            string liveFp = ComputeTmpStructuralFingerprint(fontAsset, tmpType);
            if (!string.Equals(liveFp, baseline.StructuralFingerprint, StringComparison.Ordinal))
            {
                violation = "tmp_structural_config_mutated";
                return false;
            }

            UnityEngine.Object[] allSubAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            if (allSubAssets != null)
            {
                for (int i = 0; i < allSubAssets.Length; i++)
                {
                    if (allSubAssets[i] != null && EditorUtility.IsDirty(allSubAssets[i]))
                        EditorUtility.ClearDirty(allSubAssets[i]);
                }
            }
            if (EditorUtility.IsDirty(fontAsset))
                EditorUtility.ClearDirty(fontAsset);
            return true;
        }

        private static void CaptureQualitySettingsBaseline()
        {
            UnityEngine.Object qs = LoadQualitySettingsObject();
            if (qs == null)
                return;
            if (Application.isBatchMode && EditorUtility.IsDirty(qs))
                EditorUtility.ClearDirty(qs);
            qualityDiskSha256 = ComputeFileSha256(ToFullPath(QualitySettingsAssetPath));
            qualitySerializedFingerprint = ComputeSerializedFingerprint(qs);
        }

        private static void CaptureDynamicTmpFontBaselines()
        {
            Type tmpType = ResolveTmpFontAssetType();
            if (tmpType == null)
                return;

            string[] guids = AssetDatabase.FindAssets("t:TMP_FontAsset");
            if (guids == null || guids.Length == 0)
                return;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = NormalizeAssetPath(AssetDatabase.GUIDToAssetPath(guids[i]));
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                    continue;
                UnityEngine.Object asset = AssetDatabase.LoadAssetAtPath(path, tmpType);
                if (asset == null || !IsDynamicTmpFontAsset(asset, tmpType))
                    continue;
                string diskHash = ComputeFileSha256(ToFullPath(path));
                string structFp = ComputeTmpStructuralFingerprint(asset, tmpType);
                if (!string.IsNullOrEmpty(diskHash) && !string.IsNullOrEmpty(structFp))
                {
                    TmpBaselines[path] = new TmpFontBaseline
                    {
                        AssetPath = path,
                        DiskSha256 = diskHash,
                        StructuralFingerprint = structFp,
                    };
                }
            }
        }

        private static Type ResolveTmpFontAssetType()
        {
            return Type.GetType("TMPro.TMP_FontAsset, Unity.TextMeshPro", throwOnError: false);
        }

        private static bool IsDynamicTmpFontAsset(UnityEngine.Object fontAsset, Type tmpType)
        {
            PropertyInfo popProp = tmpType.GetProperty("atlasPopulationMode", BindingFlags.Instance | BindingFlags.Public);
            if (popProp == null)
                return false;
            object val = popProp.GetValue(fontAsset);
            return val != null && string.Equals(val.ToString(), "Dynamic", StringComparison.Ordinal);
        }

        public static string ComputeTmpStructuralFingerprint(UnityEngine.Object fontAsset, Type tmpType)
        {
            var sb = new StringBuilder(512);
            void AppendProp(string name)
            {
                PropertyInfo p = tmpType.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
                object v = p?.GetValue(fontAsset);
                sb.Append(name).Append('=');
                if (v is UnityEngine.Object uo)
                    sb.Append(AssetObjectKey(uo));
                else
                    sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "<null>");
                sb.Append('\n');
            }

            AppendProp("atlasPopulationMode");
            AppendProp("material");
            AppendProp("sourceFontFile");
            AppendProp("atlasWidth");
            AppendProp("atlasHeight");
            AppendProp("atlasPadding");
            AppendProp("atlasRenderMode");
            AppendProp("isMultiAtlasTexturesEnabled");
            AppendProp("clearDynamicDataOnBuild");

            PropertyInfo fbProp = tmpType.GetProperty("fallbackFontAssetTable", BindingFlags.Instance | BindingFlags.Public);
            sb.Append("fallback=[");
            if (fbProp?.GetValue(fontAsset) is IEnumerable list)
            {
                foreach (object item in list)
                    sb.Append(AssetObjectKey(item as UnityEngine.Object)).Append(',');
            }
            sb.Append("]\n");

            PropertyInfo faceProp = tmpType.GetProperty("faceInfo", BindingFlags.Instance | BindingFlags.Public);
            object face = faceProp?.GetValue(fontAsset);
            if (face != null)
            {
                Type ft = face.GetType();
                foreach (string fn in new[] { "familyName", "styleName", "pointSize", "scale", "lineHeight", "ascentLine", "descentLine" })
                {
                    PropertyInfo fp = ft.GetProperty(fn, BindingFlags.Instance | BindingFlags.Public);
                    sb.Append("face.").Append(fn).Append('=').Append(Convert.ToString(fp?.GetValue(face), CultureInfo.InvariantCulture)).Append('\n');
                }
            }

            PropertyInfo csProp = tmpType.GetProperty("creationSettings", BindingFlags.Instance | BindingFlags.Public);
            object cs = csProp?.GetValue(fontAsset);
            if (cs != null)
            {
                Type cst = cs.GetType();
                foreach (string fn in new[] { "sourceFontFileGUID", "pointSize", "padding", "packingMode", "atlasWidth", "atlasHeight", "characterSetSelectionMode", "renderMode" })
                {
                    FieldInfo ff = cst.GetField(fn, BindingFlags.Instance | BindingFlags.Public);
                    sb.Append("cs.").Append(fn).Append('=').Append(Convert.ToString(ff?.GetValue(cs), CultureInfo.InvariantCulture)).Append('\n');
                }
            }

            return Sha256Hex(sb.ToString());
        }

        private static string AssetObjectKey(UnityEngine.Object obj)
        {
            if (obj == null)
                return "<null>";
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string guid, out long localId))
                return $"{guid}:{localId}";
#if UNITY_6000_3_OR_NEWER
            return $"entity:{obj.GetEntityId()}";
#else
            return $"inst:{obj.GetInstanceID()}";
#endif
        }

        private static UnityEngine.Object LoadQualitySettingsObject()
        {
            UnityEngine.Object[] loaded = AssetDatabase.LoadAllAssetsAtPath(QualitySettingsAssetPath);
            return loaded != null && loaded.Length > 0 ? loaded[0] : null;
        }

        public static string ComputeSerializedFingerprint(UnityEngine.Object target)
        {
            if (target == null)
                return string.Empty;
            var so = new SerializedObject(target);
            so.UpdateIfRequiredOrScript();
            SerializedProperty it = so.GetIterator();
            var sb = new StringBuilder(2048);
            bool enterChildren = true;
            while (it.Next(enterChildren))
            {
                enterChildren = true;
                sb.Append(it.propertyPath).Append(':').Append(it.propertyType).Append('=');
                switch (it.propertyType)
                {
                    case SerializedPropertyType.Integer:
                    case SerializedPropertyType.LayerMask:
                    case SerializedPropertyType.ArraySize:
                    case SerializedPropertyType.Character:
                        sb.Append(it.longValue.ToString(CultureInfo.InvariantCulture));
                        break;
                    case SerializedPropertyType.Boolean:
                        sb.Append(it.boolValue ? '1' : '0');
                        break;
                    case SerializedPropertyType.Float:
                        sb.Append(BitConverter.DoubleToInt64Bits(it.doubleValue).ToString(CultureInfo.InvariantCulture));
                        break;
                    case SerializedPropertyType.String:
                        sb.Append(it.stringValue ?? string.Empty);
                        break;
                    case SerializedPropertyType.Enum:
                        sb.Append(it.enumValueIndex.ToString(CultureInfo.InvariantCulture));
                        break;
                    case SerializedPropertyType.ObjectReference:
                        sb.Append(AssetObjectKey(it.objectReferenceValue));
                        enterChildren = false;
                        break;
                    case SerializedPropertyType.Vector2:
                        sb.Append(it.vector2Value.ToString("G9", CultureInfo.InvariantCulture));
                        enterChildren = false;
                        break;
                    case SerializedPropertyType.Vector3:
                        sb.Append(it.vector3Value.ToString("G9", CultureInfo.InvariantCulture));
                        enterChildren = false;
                        break;
                    case SerializedPropertyType.Vector4:
                        sb.Append(it.vector4Value.ToString("G9", CultureInfo.InvariantCulture));
                        enterChildren = false;
                        break;
                    case SerializedPropertyType.Color:
                        sb.Append(it.colorValue.ToString("G9", CultureInfo.InvariantCulture));
                        enterChildren = false;
                        break;
                    default:
                        sb.Append('<').Append(it.type).Append('>');
                        break;
                }
                sb.Append('\n');
            }
            return Sha256Hex(sb.ToString());
        }

        private static string NormalizeAssetPath(string path)
        {
            return string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace('\\', '/');
        }

        private static string ToFullPath(string assetRelPath)
        {
            string root = projectRoot ?? Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.GetFullPath(Path.Combine(root, assetRelPath));
        }

        private static string ComputeFileSha256(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                return string.Empty;
            using var sha = SHA256.Create();
            using FileStream fs = File.OpenRead(fullPath);
            byte[] hash = sha.ComputeHash(fs);
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static string Sha256Hex(string text)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Utf8NoBom.GetBytes(text ?? string.Empty));
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    /// <summary>
    /// Reusable test scope that snapshots QualitySettings (level, per-level renderPipeline, vSyncCount)
    /// and clears dirty ONLY when serialized state strictly matches pre-scope baseline.
    /// </summary>
    public sealed class CiQualitySettingsScope : IDisposable
    {
        private readonly int prevQualityLevel;
        private readonly RenderPipelineAsset prevRenderPipeline;
        private readonly RenderPipelineAsset[] prevPerLevelPipelines;
        private readonly int prevVSyncCount;
        private readonly UnityEngine.Object qsObject;
        private readonly bool wasDirty;
        private readonly string preScopeFingerprint;
        private bool disposed;

        public CiQualitySettingsScope()
        {
            prevQualityLevel = QualitySettings.GetQualityLevel();
            prevRenderPipeline = QualitySettings.renderPipeline;
            int count = QualitySettings.names != null ? QualitySettings.names.Length : 0;
            prevPerLevelPipelines = new RenderPipelineAsset[count];
            for (int i = 0; i < count; i++)
                prevPerLevelPipelines[i] = QualitySettings.GetRenderPipelineAssetAt(i);
            prevVSyncCount = QualitySettings.vSyncCount;

            UnityEngine.Object[] loaded = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset");
            qsObject = loaded != null && loaded.Length > 0 ? loaded[0] : null;
            wasDirty = qsObject != null && EditorUtility.IsDirty(qsObject);
            preScopeFingerprint = qsObject != null ? CiReadOnlyAssetHygieneGuard.ComputeSerializedFingerprint(qsObject) : string.Empty;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            for (int i = 0; i < prevPerLevelPipelines.Length; i++)
            {
                if (QualitySettings.GetRenderPipelineAssetAt(i) != prevPerLevelPipelines[i])
                {
                    QualitySettings.SetQualityLevel(i, applyExpensiveChanges: false);
                    QualitySettings.renderPipeline = prevPerLevelPipelines[i];
                }
            }
            if (QualitySettings.GetQualityLevel() != prevQualityLevel)
                QualitySettings.SetQualityLevel(prevQualityLevel, applyExpensiveChanges: false);
            QualitySettings.renderPipeline = prevRenderPipeline;
            QualitySettings.vSyncCount = prevVSyncCount;

            if (qsObject != null && !wasDirty && !string.IsNullOrEmpty(preScopeFingerprint))
            {
                string postFp = CiReadOnlyAssetHygieneGuard.ComputeSerializedFingerprint(qsObject);
                if (string.Equals(postFp, preScopeFingerprint, StringComparison.Ordinal))
                    EditorUtility.ClearDirty(qsObject);
            }
        }
    }
}
