using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.PlayerRouting.Editor
{
    public sealed class PlayerServicesSetupOptions
    {
        public string ResourcesRootFolder = "Assets/Resources";
        public bool SaveProjectDescriptor = true;
        public bool ClearLegacyOriginsOnSync = true;
        public bool PreferExactTargetFolder = false;
        public BuildTarget? ValidationBuildTarget;
    }

    public sealed class PlayerServicesSetupResult
    {
        public bool Succeeded => Validation != null && !Validation.HasErrors && string.IsNullOrEmpty(Error);
        public string Error = string.Empty;
        public List<string> WrittenPaths = new List<string>();
        public PlayerServicesValidationReport Validation = new PlayerServicesValidationReport();
    }

    /// <summary>
    /// Idempotent one-click setup engine backing <c>Tools/ZeroEngine/Player Services/Setup</c>.
    /// Applies a zero-secret server descriptor to <c>ZeroEnginePlayerRoutingConfig.asset</c>,
    /// <c>ZGSAnalyticsConfig.asset</c> (when ZGS.Analytics is installed), and
    /// <c>LeaderboardTrust.json</c> without ever creating duplicates or storing server secrets.
    /// </summary>
    public static class PlayerServicesSetupService
    {
        [Serializable]
        private sealed class LeaderboardTrustWriteModel
        {
            public bool enabled;
            public bool collectEvidence;
            public string endpoint;
            public string boardPrefix;
            public string inputBoardPrefix;
            public TestProfileWriteModel pobtest;
        }

        [Serializable]
        private sealed class TestProfileWriteModel
        {
            public bool enabled;
            public bool collectEvidence;
            public string boardPrefix;
            public string inputBoardPrefix;
        }

        public static PlayerServicesSetupResult ApplyFromDescriptorFile(
            string descriptorJsonPath,
            PlayerServicesSetupOptions options = null)
        {
            var result = new PlayerServicesSetupResult();
            if (string.IsNullOrWhiteSpace(descriptorJsonPath) || !File.Exists(descriptorJsonPath))
            {
                result.Error = $"Descriptor file not found: '{descriptorJsonPath}'.";
                return result;
            }

            string rawJson = File.ReadAllText(descriptorJsonPath);
            if (!PlayerServicesDescriptor.TryParseJson(rawJson, out var descriptor, out string parseError))
            {
                result.Error = parseError;
                return result;
            }

            return ApplyDescriptor(descriptor, options);
        }

        public static PlayerServicesSetupResult ApplyDescriptor(
            PlayerServicesDescriptor descriptor,
            PlayerServicesSetupOptions options = null)
        {
            var result = new PlayerServicesSetupResult();
            if (descriptor == null)
            {
                result.Error = "Descriptor is null.";
                return result;
            }

            options ??= new PlayerServicesSetupOptions();
            string resourcesRoot = (options.ResourcesRootFolder ?? "Assets/Resources").Replace('\\', '/').TrimEnd('/');
            EnsureAssetFolderExists(resourcesRoot);

            // 1. Idempotently create or update ZeroEnginePlayerRoutingConfig.asset
            string routingPath = options.PreferExactTargetFolder
                ? $"{resourcesRoot}/ZeroEnginePlayerRoutingConfig.asset"
                : ResolveSingleOrDefaultPath("t:ZeroEnginePlayerRoutingConfig", $"{resourcesRoot}/ZeroEnginePlayerRoutingConfig.asset");
            var routingAsset = AssetDatabase.LoadAssetAtPath<ZeroEnginePlayerRoutingConfig>(routingPath);
            if (routingAsset == null)
            {
                EnsureParentAssetFolder(routingPath);
                routingAsset = ScriptableObject.CreateInstance<ZeroEnginePlayerRoutingConfig>();
                AssetDatabase.CreateAsset(routingAsset, routingPath);
            }

            routingAsset.enabled = descriptor.routing?.enabled ?? true;
            routingAsset.environment = string.IsNullOrWhiteSpace(descriptor.routing?.environment)
                ? (string.IsNullOrWhiteSpace(descriptor.environment) ? PlayerRouteEnvironment.DefaultEnvironment : descriptor.environment.Trim())
                : descriptor.routing.environment.Trim();
            routingAsset.directOrigin = (descriptor.routing?.directOrigin ?? ZeroEnginePlayerRoutingConfig.DefaultDirectOrigin).Trim();
            routingAsset.edgeOrigin = (descriptor.routing?.edgeOrigin ?? ZeroEnginePlayerRoutingConfig.DefaultEdgeOrigin).Trim();
            routingAsset.allowedLogicalOrigins = descriptor.routing?.allowedLogicalOrigins != null && descriptor.routing.allowedLogicalOrigins.Length > 0
                ? descriptor.routing.allowedLogicalOrigins.Select(x => (x ?? string.Empty).Trim()).Where(x => x.Length > 0).ToArray()
                : (string[])ZeroEnginePlayerRoutingConfig.DefaultAllowedLogicalOrigins.Clone();
            routingAsset.regionMode = ParseRegionMode(descriptor.routing?.regionMode);
            EditorUtility.SetDirty(routingAsset);
            result.WrittenPaths.Add(routingPath);

            // 2. Idempotently create or update ZGSAnalyticsConfig.asset when analytics is enabled & type is available
            if (descriptor.analytics != null && descriptor.analytics.enabled)
            {
                Type analyticsType = FindLoadedType("ZGS.Analytics.ZGSAnalyticsConfig");
                if (analyticsType != null)
                {
                    string analyticsPath = options.PreferExactTargetFolder
                        ? $"{resourcesRoot}/ZGSAnalyticsConfig.asset"
                        : ResolveSingleOrDefaultPath("t:ZGSAnalyticsConfig", $"{resourcesRoot}/ZGSAnalyticsConfig.asset");
                    var analyticsAsset = AssetDatabase.LoadAssetAtPath(analyticsPath, analyticsType);
                    if (analyticsAsset == null)
                    {
                        EnsureParentAssetFolder(analyticsPath);
                        analyticsAsset = ScriptableObject.CreateInstance(analyticsType);
                        AssetDatabase.CreateAsset(analyticsAsset, analyticsPath);
                    }

                    var so = new SerializedObject(analyticsAsset);
                    SetBool(so, "EnableAnalytics", true);
                    SetString(so, "appId", descriptor.appId.Trim());
                    SetString(so, "zgsServerUrl", (descriptor.analytics.serverUrl ?? string.Empty).Trim());
                    SetBool(so, "enableDirectUploadV2", descriptor.analytics.enableDirectUploadV2);
                    SetString(so, "expectedCosBucketAppId", (descriptor.analytics.expectedCosBucketAppId ?? string.Empty).Trim());
                    SetString(so, "artifactUploadDomain", string.IsNullOrWhiteSpace(descriptor.analytics.artifactUploadDomain)
                        ? "prod"
                        : descriptor.analytics.artifactUploadDomain.Trim().ToLowerInvariant());
                    if (options.ClearLegacyOriginsOnSync)
                    {
                        SetString(so, "zgsDirectOrigin", string.Empty);
                        SetString(so, "zgsEdgeOrigin", string.Empty);
                    }
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(analyticsAsset);
                    result.WrittenPaths.Add(analyticsPath);
                }
            }

            // 3. Idempotently create or update LeaderboardTrust.json when leaderboards are enabled
            if (descriptor.leaderboards != null && descriptor.leaderboards.enabled)
            {
                string lbPath = options.PreferExactTargetFolder
                    ? $"{resourcesRoot}/LeaderboardTrust.json"
                    : ResolveSingleLeaderboardJsonPath($"{resourcesRoot}/LeaderboardTrust.json");
                EnsureParentAssetFolder(lbPath);
                var model = new LeaderboardTrustWriteModel
                {
                    enabled = true,
                    collectEvidence = descriptor.leaderboards.collectEvidence,
                    endpoint = (descriptor.leaderboards.endpoint ?? string.Empty).Trim(),
                    boardPrefix = (descriptor.leaderboards.boardPrefix ?? string.Empty).Trim(),
                    inputBoardPrefix = (descriptor.leaderboards.inputBoardPrefix ?? string.Empty).Trim(),
                    pobtest = descriptor.leaderboards.testProfile != null && descriptor.leaderboards.testProfile.enabled
                        ? new TestProfileWriteModel
                        {
                            enabled = true,
                            collectEvidence = descriptor.leaderboards.testProfile.collectEvidence,
                            boardPrefix = (descriptor.leaderboards.testProfile.boardPrefix ?? string.Empty).Trim(),
                            inputBoardPrefix = (descriptor.leaderboards.testProfile.inputBoardPrefix ?? string.Empty).Trim()
                        }
                        : null
                };
                string json = JsonUtility.ToJson(model, prettyPrint: true) + "\n";
                File.WriteAllText(Path.GetFullPath(lbPath), json);
                AssetDatabase.ImportAsset(lbPath, ImportAssetOptions.ForceSynchronousImport);
                result.WrittenPaths.Add(lbPath);
            }

            // 4. Persist zero-secret descriptor copy under ProjectSettings/ (outside Resources/ so it never ships)
            if (options.SaveProjectDescriptor)
            {
                string descPath = Path.GetFullPath(PlayerServicesValidator.ProjectDescriptorRelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(descPath));
                File.WriteAllText(descPath, descriptor.ToJson(prettyPrint: true) + "\n");
                result.WrittenPaths.Add(PlayerServicesValidator.ProjectDescriptorRelativePath);
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            result.Validation = PlayerServicesValidator.ValidateProject(
                buildTarget: options.ValidationBuildTarget,
                expectedDescriptor: descriptor);
            return result;
        }

        private static string ResolveSingleOrDefaultPath(string filter, string defaultAssetPath)
        {
            var existing = AssetDatabase.FindAssets(filter)
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.Replace('\\', '/').IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return existing.Count == 1 ? existing[0] : defaultAssetPath;
        }

        private static string ResolveSingleLeaderboardJsonPath(string defaultAssetPath)
        {
            var existing = AssetDatabase.FindAssets("LeaderboardTrust t:TextAsset")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.Replace('\\', '/').IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            string.Equals(Path.GetFileName(p), "LeaderboardTrust.json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return existing.Count == 1 ? existing[0] : defaultAssetPath;
        }

        private static PlayerRouteRegionMode ParseRegionMode(string raw)
        {
            if (Enum.TryParse<PlayerRouteRegionMode>(raw, ignoreCase: true, out var parsed))
                return parsed;
            return PlayerRouteRegionMode.Auto;
        }

        private static Type FindLoadedType(string fullName)
        {
            var direct = Type.GetType(fullName + ", ZGS.Analytics", throwOnError: false);
            if (direct != null) return direct;
            foreach (var t in TypeCache.GetTypesDerivedFrom<ScriptableObject>())
            {
                if (t != null && string.Equals(t.FullName, fullName, StringComparison.Ordinal))
                    return t;
            }
            return null;
        }

        private static void SetBool(SerializedObject so, string propName, bool value)
        {
            var p = so.FindProperty(propName);
            if (p != null && p.propertyType == SerializedPropertyType.Boolean)
                p.boolValue = value;
        }

        private static void SetString(SerializedObject so, string propName, string value)
        {
            var p = so.FindProperty(propName);
            if (p != null && p.propertyType == SerializedPropertyType.String)
                p.stringValue = value ?? string.Empty;
        }

        private static void EnsureParentAssetFolder(string assetPath)
        {
            string dir = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(dir))
                EnsureAssetFolderExists(dir);
        }

        private static void EnsureAssetFolderExists(string folderPath)
        {
            string norm = folderPath.Replace('\\', '/').TrimEnd('/');
            if (AssetDatabase.IsValidFolder(norm))
                return;
            string[] parts = norm.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                    AssetDatabase.CreateFolder(current, parts[i]);
                current = next;
            }
        }
    }
}
