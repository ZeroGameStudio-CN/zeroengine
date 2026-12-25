using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.PlayerRouting.Editor
{
    internal sealed class PlayerServicesProjectSnapshot
    {
        public BuildTarget? BuildTarget;
        public bool AllowUnsupportedPlatformOverride;
        public PlayerServicesDescriptor ExpectedDescriptor;

        public List<string> RoutingConfigPaths = new List<string>();
        public ZeroEnginePlayerRoutingConfig RoutingConfig;

        public List<string> AnalyticsConfigPaths = new List<string>();
        public bool AnalyticsEnabled;
        public string AnalyticsAppId = string.Empty;
        public string AnalyticsServerUrl = string.Empty;
        public string AnalyticsSecret = string.Empty;
        public string AnalyticsUploadSecret = string.Empty;
        public string AnalyticsLegacyDirectOrigin = string.Empty;
        public string AnalyticsLegacyEdgeOrigin = string.Empty;
        public bool AnalyticsEnableDirectUploadV2;
        public string AnalyticsExpectedCosBucketAppId = string.Empty;
        public string AnalyticsArtifactUploadDomain = "prod";
        public string AnalyticsCanaryUploadSecret = string.Empty;

        public List<string> LeaderboardConfigPaths = new List<string>();
        public string LeaderboardConfigRawJson = string.Empty;

        public bool HasRoutingLinkXml;
        public bool HasLeaderboardLinkXml;
        public bool HasIdentityAuthProvider;
        public List<string> ExtraResourcesSecrets = new List<string>();

        public bool HasAnyPlayerServicesConfig =>
            RoutingConfigPaths.Count > 0 ||
            AnalyticsConfigPaths.Count > 0 ||
            LeaderboardConfigPaths.Count > 0 ||
            ExpectedDescriptor != null;
    }

    /// <summary>
    /// Unified validation engine shared by <c>Tools/ZeroEngine/Player Services/Setup</c>
    /// and <see cref="PlayerServicesBuildGuard"/> (<see cref="UnityEditor.Build.IPreprocessBuildWithReport"/>).
    /// </summary>
    public static class PlayerServicesValidator
    {
        public const string ProjectDescriptorRelativePath = "ProjectSettings/ZeroEnginePlayerServicesDescriptor.json";

        private static readonly Regex AppIdRegex = new Regex("^[A-Za-z][A-Za-z0-9_-]{1,31}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex CosBucketAppIdRegex = new Regex("^[a-z0-9][a-z0-9-]{1,48}-[0-9]{6,}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex PlaceholderTokenRegex = new Regex(
            "^(?:your[_-]?.*|change[_-]?me.*|replace[_-]?me.*|todo.*|placeholder.*|example.*|<.*>|xxx+|dummy.*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex ForbiddenPackageSecretRegex = new Regex(
            "(?:-----BEGIN\\s+[A-Z ]*PRIVATE\\s+KEY-----|\\bAKID[A-Za-z0-9]{16,}\\b|\\bAKIA[0-9A-Z]{16}\\b|\"(?:runSigningKey|platformAuthKey|steamPublisherKey|steamWebApiKey|privateKey|cosSecretKey|cosSecretId)\"\\s*:)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        [Serializable]
        private sealed class LeaderboardTrustProbe
        {
            public bool enabled;
            public string endpoint;
            public string directOrigin;
            public string edgeOrigin;
            public string boardPrefix;
        }

        public static bool IsSupportedNativePlatform(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                case BuildTarget.StandaloneOSX:
                case BuildTarget.StandaloneLinux64:
                case BuildTarget.iOS:
                case BuildTarget.Android:
                    return true;
                default:
                    return false;
            }
        }

        public static PlayerServicesValidationReport ValidateProject(
            BuildTarget? buildTarget = null,
            PlayerServicesDescriptor expectedDescriptor = null,
            bool allowUnsupportedPlatformOverride = false)
        {
            var snapshot = CaptureProjectSnapshot(buildTarget, expectedDescriptor, allowUnsupportedPlatformOverride);
            return ValidateSnapshot(snapshot);
        }

        public static bool TryLoadSavedProjectDescriptor(out PlayerServicesDescriptor descriptor, out string error)
        {
            descriptor = null;
            error = null;
            string fullPath = Path.GetFullPath(ProjectDescriptorRelativePath);
            if (!File.Exists(fullPath))
                return false;
            return PlayerServicesDescriptor.TryParseJson(File.ReadAllText(fullPath), out descriptor, out error);
        }

        internal static PlayerServicesProjectSnapshot CaptureProjectSnapshot(
            BuildTarget? buildTarget,
            PlayerServicesDescriptor expectedDescriptor,
            bool allowUnsupportedPlatformOverride)
        {
            var snap = new PlayerServicesProjectSnapshot
            {
                BuildTarget = buildTarget,
                AllowUnsupportedPlatformOverride = allowUnsupportedPlatformOverride,
                ExpectedDescriptor = expectedDescriptor,
            };

            if (snap.ExpectedDescriptor == null && TryLoadSavedProjectDescriptor(out var savedDesc, out _))
                snap.ExpectedDescriptor = savedDesc;

            // 1. Discover ZeroEnginePlayerRoutingConfig assets under Resources/
            snap.RoutingConfigPaths.AddRange(DiscoverRoutingConfigPaths());
            if (snap.RoutingConfigPaths.Count > 0)
                snap.RoutingConfig = AssetDatabase.LoadAssetAtPath<ZeroEnginePlayerRoutingConfig>(snap.RoutingConfigPaths[0]);
            if (snap.RoutingConfig == null)
            {
                var loaded = Resources.Load<ZeroEnginePlayerRoutingConfig>(ZeroEnginePlayerRoutingConfig.DefaultResourcePath);
                if (loaded != null)
                {
                    snap.RoutingConfig = loaded;
                    string path = AssetDatabase.GetAssetPath(loaded);
                    if (!string.IsNullOrEmpty(path) && !snap.RoutingConfigPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                        snap.RoutingConfigPaths.Add(path);
                }
            }

            // 2. Discover ZGSAnalyticsConfig assets via reflection/SerializedObject (zero hard dependency on ZGS.Analytics)
            snap.AnalyticsConfigPaths.AddRange(DiscoverAnalyticsConfigPaths());
            if (snap.AnalyticsConfigPaths.Count > 0)
            {
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(snap.AnalyticsConfigPaths[0]);
                if (obj != null)
                    PopulateAnalyticsFromSerializedObject(new SerializedObject(obj), snap);
            }

            // 3. Discover LeaderboardTrust.json under Resources/
            snap.LeaderboardConfigPaths.AddRange(DiscoverLeaderboardConfigPaths());
            if (snap.LeaderboardConfigPaths.Count > 0)
            {
                var textAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(snap.LeaderboardConfigPaths[0]);
                snap.LeaderboardConfigRawJson = textAsset != null ? textAsset.text : string.Empty;
            }

            // 4. Scan Resources/*.player-services.json or *.json for accidental server secret leaks
            foreach (string guid in AssetDatabase.FindAssets("t:TextAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!IsUnderResources(path)) continue;
                string fileName = Path.GetFileName(path);
                if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                if (!fileName.Equals("LeaderboardTrust.json", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.EndsWith(".player-services.json", StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Contains("PlayerServices", StringComparison.OrdinalIgnoreCase))
                    continue;

                var ta = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
                if (ta != null && ForbiddenPackageSecretRegex.IsMatch(ta.text ?? string.Empty))
                    snap.ExtraResourcesSecrets.Add(path);
            }

            // 5. Verify IL2CPP link.xml protection & identity auth provider types
            snap.HasRoutingLinkXml = File.Exists("Packages/com.zerogamestudio.analytics/Runtime/PlayerRouting/Unity/link.xml") ||
                                     AssetDatabase.FindAssets("link").Any(g =>
                                     {
                                         string p = AssetDatabase.GUIDToAssetPath(g);
                                         return p.EndsWith("link.xml", StringComparison.OrdinalIgnoreCase) &&
                                                (p.IndexOf("PlayerRouting", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                 p.IndexOf("player-routing", StringComparison.OrdinalIgnoreCase) >= 0);
                                     });
            snap.HasLeaderboardLinkXml = File.Exists("Packages/com.zerogamestudio.analytics/Runtime/Leaderboards/Unity/link.xml") ||
                                         AssetDatabase.FindAssets("link").Any(g =>
                                         {
                                             string p = AssetDatabase.GUIDToAssetPath(g);
                                             return p.EndsWith("link.xml", StringComparison.OrdinalIgnoreCase) &&
                                                    p.IndexOf("leaderboards", StringComparison.OrdinalIgnoreCase) >= 0;
                                         });
            snap.HasIdentityAuthProvider = DetectIdentityAuthProviderInLoadedAssemblies();
            return snap;
        }

        internal static PlayerServicesValidationReport ValidateSnapshot(PlayerServicesProjectSnapshot snap)
        {
            var report = new PlayerServicesValidationReport();
            if (snap == null)
            {
                report.AddError("null_snapshot", "Validation snapshot cannot be null.");
                return report;
            }

            // 1. Platform support gate
            if (snap.BuildTarget.HasValue &&
                !IsSupportedNativePlatform(snap.BuildTarget.Value) &&
                !snap.AllowUnsupportedPlatformOverride)
            {
                report.AddError(
                    "unsupported_platform",
                    $"BuildTarget '{snap.BuildTarget.Value}' is marked unsupported by ZeroEngine Player Services until platform-verified (only Windows/macOS/Linux/iOS/Android native targets are graduated).");
            }

            // 2. Duplicate resource assets
            if (snap.RoutingConfigPaths.Count > 1)
                report.AddError("duplicate_routing_config",
                    $"Found {snap.RoutingConfigPaths.Count} ZeroEnginePlayerRoutingConfig assets under Resources/: {string.Join(", ", snap.RoutingConfigPaths)}",
                    snap.RoutingConfigPaths[0]);
            if (snap.AnalyticsConfigPaths.Count > 1)
                report.AddError("duplicate_analytics_config",
                    $"Found {snap.AnalyticsConfigPaths.Count} ZGSAnalyticsConfig assets under Resources/: {string.Join(", ", snap.AnalyticsConfigPaths)}",
                    snap.AnalyticsConfigPaths[0]);
            if (snap.LeaderboardConfigPaths.Count > 1)
                report.AddError("duplicate_leaderboard_config",
                    $"Found {snap.LeaderboardConfigPaths.Count} LeaderboardTrust.json files under Resources/: {string.Join(", ", snap.LeaderboardConfigPaths)}",
                    snap.LeaderboardConfigPaths[0]);

            // 3. Routing config validation
            PlayerRouteEndpoints activeEndpoints = null;
            string routingPath = snap.RoutingConfigPaths.FirstOrDefault() ?? "Resources/ZeroEnginePlayerRoutingConfig.asset";
            if (snap.RoutingConfig != null)
            {
                ValidateRoutingConfig(snap.RoutingConfig, routingPath, report, out activeEndpoints);
            }
            else if (snap.ExpectedDescriptor?.routing?.enabled == true)
            {
                report.AddError("missing_routing_config",
                    "Descriptor enables dual-entry routing, but Resources/ZeroEnginePlayerRoutingConfig.asset is missing.");
            }

            // 4. Analytics config validation
            string analyticsPath = snap.AnalyticsConfigPaths.FirstOrDefault() ?? "Resources/ZGSAnalyticsConfig.asset";
            if (snap.AnalyticsConfigPaths.Count > 0 && snap.AnalyticsEnabled)
            {
                ValidateAnalyticsConfig(snap, analyticsPath, activeEndpoints, report);
            }
            else if (snap.ExpectedDescriptor?.analytics?.enabled == true)
            {
                report.AddError("missing_analytics_config",
                    "Descriptor enables Analytics, but Resources/ZGSAnalyticsConfig.asset is missing or disabled.");
            }

            // 5. LeaderboardTrust.json validation
            string lbPath = snap.LeaderboardConfigPaths.FirstOrDefault() ?? "Resources/LeaderboardTrust.json";
            LeaderboardTrustProbe lbProbe = null;
            if (snap.LeaderboardConfigPaths.Count > 0)
            {
                ValidateLeaderboardConfig(snap, lbPath, activeEndpoints, report, out lbProbe);
            }
            else if (snap.ExpectedDescriptor?.leaderboards?.enabled == true)
            {
                report.AddError("missing_leaderboard_config",
                    "Descriptor enables Leaderboards, but Resources/LeaderboardTrust.json is missing.");
            }

            // 6. Descriptor cross-check
            if (snap.ExpectedDescriptor != null)
            {
                ValidateAgainstDescriptor(snap, snap.ExpectedDescriptor, lbProbe, report);
            }

            // 7. IL2CPP link.xml stripping protection
            if (snap.RoutingConfig != null && !snap.HasRoutingLinkXml)
            {
                report.AddError("missing_il2cpp_link_xml",
                    "Missing IL2CPP stripping protection link.xml for com.zerogamestudio.zeroengine.player-routing.");
            }
            if ((lbProbe?.enabled == true || snap.ExpectedDescriptor?.leaderboards?.enabled == true) && !snap.HasLeaderboardLinkXml)
            {
                report.AddWarning("missing_leaderboard_link_xml",
                    "Could not locate link.xml for com.zerogamestudio.zeroengine.leaderboards; verify IL2CPP High stripping preserves leaderboard DTOs.");
            }

            // 8. Platform identity adapter presence when leaderboards require auth providers
            if ((lbProbe?.enabled == true) &&
                snap.ExpectedDescriptor?.leaderboards?.enabled == true &&
                snap.ExpectedDescriptor.leaderboards.authProviders != null &&
                snap.ExpectedDescriptor.leaderboards.authProviders.Length > 0 &&
                !snap.HasIdentityAuthProvider)
            {
                report.AddError("missing_identity_auth_provider",
                    $"Leaderboards declare authProviders=[{string.Join(", ", snap.ExpectedDescriptor.leaderboards.authProviders)}] but no ILeaderboardIdentityAuthProvider / ILeaderboardWebAuthProvider / SteamLeaderboardProvider implementation was found in loaded assemblies.");
            }

            // 9. Secret-in-package scan across Resources JSON files
            foreach (string leakyPath in snap.ExtraResourcesSecrets)
            {
                report.AddError("secret_in_package",
                    "Detected forbidden server credential or private key material inside packaged Resources JSON.",
                    leakyPath);
            }

            if (!report.HasErrors)
                report.AddInfo("validation_passed", "All ZeroEngine Player Services checks passed.");
            return report;
        }

        private static void ValidateRoutingConfig(
            ZeroEnginePlayerRoutingConfig cfg,
            string assetPath,
            PlayerServicesValidationReport report,
            out PlayerRouteEndpoints endpoints)
        {
            endpoints = null;
            if (!cfg.enabled)
                return;

            if (!IsValidPublicHttpsOrigin(cfg.directOrigin))
                report.AddError("invalid_direct_origin", $"directOrigin must be a valid public HTTPS origin: '{cfg.directOrigin}'.", assetPath);
            if (!IsValidPublicHttpsOrigin(cfg.edgeOrigin))
                report.AddError("invalid_edge_origin", $"edgeOrigin must be a valid public HTTPS origin: '{cfg.edgeOrigin}'.", assetPath);
            if (NormalizeOrigin(cfg.directOrigin) == NormalizeOrigin(cfg.edgeOrigin) && !string.IsNullOrEmpty(cfg.directOrigin))
                report.AddError("identical_routing_origins", "directOrigin and edgeOrigin must be distinct.", assetPath);

            if (string.IsNullOrWhiteSpace(cfg.environment) || IsPlaceholder(cfg.environment))
                report.AddError("invalid_environment", $"Routing environment is invalid or placeholder: '{cfg.environment}'.", assetPath);

            if (cfg.allowedLogicalOrigins == null || cfg.allowedLogicalOrigins.Length == 0)
            {
                report.AddError("empty_allowed_logical_origins", "allowedLogicalOrigins must list at least one logical HTTPS origin.", assetPath);
            }
            else
            {
                foreach (string origin in cfg.allowedLogicalOrigins)
                {
                    if (!IsValidPublicHttpsOrigin(origin))
                        report.AddError("invalid_logical_origin", $"Invalid logical origin in allowedLogicalOrigins: '{origin}'.", assetPath);
                }
            }

            if (cfg.TryBuildEndpoints(out var built, out string err))
            {
                endpoints = built;
            }
            else
            {
                report.AddError("invalid_routing_endpoints", $"PlayerRouteEndpoints rejected config: {err}", assetPath);
            }
        }

        private static void ValidateAnalyticsConfig(
            PlayerServicesProjectSnapshot snap,
            string assetPath,
            PlayerRouteEndpoints activeEndpoints,
            PlayerServicesValidationReport report)
        {
            if (string.IsNullOrWhiteSpace(snap.AnalyticsAppId) ||
                !AppIdRegex.IsMatch(snap.AnalyticsAppId.Trim()) ||
                IsPlaceholder(snap.AnalyticsAppId))
            {
                report.AddError("invalid_analytics_appid", $"ZGSAnalyticsConfig.appId is invalid or placeholder: '{snap.AnalyticsAppId}'.", assetPath);
            }

            if (!IsValidPublicHttpsUrl(snap.AnalyticsServerUrl))
            {
                report.AddError("invalid_analytics_server_url", $"ZGSAnalyticsConfig.zgsServerUrl must be a valid non-placeholder HTTPS URL: '{snap.AnalyticsServerUrl}'.", assetPath);
            }
            else if (activeEndpoints != null && !activeEndpoints.IsAllowedLogicalUri(new Uri(snap.AnalyticsServerUrl)))
            {
                report.AddError("analytics_origin_not_allowlisted",
                    $"ZGSAnalyticsConfig.zgsServerUrl ('{snap.AnalyticsServerUrl}') is not allowlisted in ZeroEnginePlayerRoutingConfig.allowedLogicalOrigins.",
                    assetPath);
            }

            if (IsPlaceholder(snap.AnalyticsSecret))
                report.AddError("placeholder_analytics_secret", "ZGSAnalyticsConfig.zgsSecret contains a placeholder value.", assetPath);
            if (!string.IsNullOrWhiteSpace(snap.AnalyticsUploadSecret) && IsPlaceholder(snap.AnalyticsUploadSecret))
                report.AddError("placeholder_upload_secret", "ZGSAnalyticsConfig.zgsUploadSecret contains a placeholder value.", assetPath);

            string domain = string.IsNullOrWhiteSpace(snap.AnalyticsArtifactUploadDomain)
                ? "prod"
                : snap.AnalyticsArtifactUploadDomain.Trim().ToLowerInvariant();
            if (domain != "prod" && domain != "canary")
                report.AddError("invalid_upload_domain", $"ZGSAnalyticsConfig.artifactUploadDomain must be 'prod' or 'canary', got '{snap.AnalyticsArtifactUploadDomain}'.", assetPath);
            if (domain == "prod" && !string.IsNullOrWhiteSpace(snap.AnalyticsCanaryUploadSecret))
                report.AddError("canary_secret_in_prod", "canaryUploadSecret must be empty when artifactUploadDomain is 'prod'.", assetPath);

            if (!string.IsNullOrWhiteSpace(snap.AnalyticsExpectedCosBucketAppId) &&
                !CosBucketAppIdRegex.IsMatch(snap.AnalyticsExpectedCosBucketAppId.Trim()))
            {
                report.AddError("invalid_cos_bucket_appid",
                    $"expectedCosBucketAppId must match '<bucket>-<appid>' format: '{snap.AnalyticsExpectedCosBucketAppId}'.",
                    assetPath);
            }

            // Legacy dual-origin conflict check against single ZeroEnginePlayerRoutingConfig
            if (snap.RoutingConfig != null && snap.RoutingConfig.enabled)
            {
                CheckLegacyOriginConflict(snap.AnalyticsLegacyDirectOrigin, snap.RoutingConfig.directOrigin, "ZGSAnalyticsConfig.zgsDirectOrigin", assetPath, report);
                CheckLegacyOriginConflict(snap.AnalyticsLegacyEdgeOrigin, snap.RoutingConfig.edgeOrigin, "ZGSAnalyticsConfig.zgsEdgeOrigin", assetPath, report);
            }
        }

        private static void ValidateLeaderboardConfig(
            PlayerServicesProjectSnapshot snap,
            string assetPath,
            PlayerRouteEndpoints activeEndpoints,
            PlayerServicesValidationReport report,
            out LeaderboardTrustProbe probe)
        {
            probe = null;
            if (ForbiddenPackageSecretRegex.IsMatch(snap.LeaderboardConfigRawJson ?? string.Empty))
            {
                report.AddError("secret_in_package",
                    "LeaderboardTrust.json contains forbidden server signing/publisher key material.",
                    assetPath);
            }

            try
            {
                probe = JsonUtility.FromJson<LeaderboardTrustProbe>(snap.LeaderboardConfigRawJson);
            }
            catch (Exception ex)
            {
                report.AddError("invalid_leaderboard_json", $"Failed to parse LeaderboardTrust.json: {ex.Message}", assetPath);
                return;
            }

            if (probe == null || !probe.enabled)
                return;

            if (!IsValidPublicHttpsUrl(probe.endpoint))
            {
                report.AddError("invalid_leaderboard_endpoint", $"LeaderboardTrust.endpoint must be a valid non-placeholder HTTPS URL: '{probe.endpoint}'.", assetPath);
            }
            else if (activeEndpoints != null && !activeEndpoints.IsAllowedLogicalUri(new Uri(probe.endpoint)))
            {
                report.AddError("leaderboard_origin_not_allowlisted",
                    $"LeaderboardTrust.endpoint ('{probe.endpoint}') is not allowlisted in ZeroEnginePlayerRoutingConfig.allowedLogicalOrigins.",
                    assetPath);
            }

            if (string.IsNullOrWhiteSpace(probe.boardPrefix) || IsPlaceholder(probe.boardPrefix))
                report.AddError("invalid_leaderboard_prefix", $"LeaderboardTrust.boardPrefix is invalid or placeholder: '{probe.boardPrefix}'.", assetPath);

            if (snap.RoutingConfig != null && snap.RoutingConfig.enabled)
            {
                CheckLegacyOriginConflict(probe.directOrigin, snap.RoutingConfig.directOrigin, "LeaderboardTrust.directOrigin", assetPath, report);
                CheckLegacyOriginConflict(probe.edgeOrigin, snap.RoutingConfig.edgeOrigin, "LeaderboardTrust.edgeOrigin", assetPath, report);
            }
        }

        private static void ValidateAgainstDescriptor(
            PlayerServicesProjectSnapshot snap,
            PlayerServicesDescriptor desc,
            LeaderboardTrustProbe lbProbe,
            PlayerServicesValidationReport report)
        {
            if (snap.RoutingConfig != null && desc.routing != null && desc.routing.enabled)
            {
                if (!string.Equals(NormalizeOrigin(snap.RoutingConfig.directOrigin), NormalizeOrigin(desc.routing.directOrigin), StringComparison.OrdinalIgnoreCase))
                    report.AddError("descriptor_routing_mismatch", $"directOrigin '{snap.RoutingConfig.directOrigin}' does not match descriptor '{desc.routing.directOrigin}'.");
                if (!string.Equals(NormalizeOrigin(snap.RoutingConfig.edgeOrigin), NormalizeOrigin(desc.routing.edgeOrigin), StringComparison.OrdinalIgnoreCase))
                    report.AddError("descriptor_routing_mismatch", $"edgeOrigin '{snap.RoutingConfig.edgeOrigin}' does not match descriptor '{desc.routing.edgeOrigin}'.");
                if (!string.Equals(snap.RoutingConfig.environment?.Trim(), desc.environment?.Trim(), StringComparison.OrdinalIgnoreCase))
                    report.AddError("descriptor_environment_mismatch", $"Routing environment '{snap.RoutingConfig.environment}' does not match descriptor '{desc.environment}'.");
            }

            if (snap.AnalyticsEnabled && desc.analytics != null && desc.analytics.enabled)
            {
                if (!string.Equals(snap.AnalyticsAppId?.Trim(), desc.appId?.Trim(), StringComparison.Ordinal))
                    report.AddError("descriptor_appid_mismatch", $"ZGSAnalyticsConfig.appId '{snap.AnalyticsAppId}' does not match descriptor '{desc.appId}'.");
                if (!string.Equals(NormalizeOrigin(snap.AnalyticsServerUrl), NormalizeOrigin(desc.analytics.serverUrl), StringComparison.OrdinalIgnoreCase))
                    report.AddError("descriptor_analytics_url_mismatch", $"zgsServerUrl '{snap.AnalyticsServerUrl}' does not match descriptor '{desc.analytics.serverUrl}'.");
                if (!string.IsNullOrWhiteSpace(desc.analytics.expectedCosBucketAppId) &&
                    !string.Equals(snap.AnalyticsExpectedCosBucketAppId?.Trim(), desc.analytics.expectedCosBucketAppId.Trim(), StringComparison.Ordinal))
                {
                    report.AddError("descriptor_cos_bucket_mismatch",
                        $"expectedCosBucketAppId '{snap.AnalyticsExpectedCosBucketAppId}' does not match descriptor '{desc.analytics.expectedCosBucketAppId}'.");
                }
            }

            if (lbProbe != null && lbProbe.enabled && desc.leaderboards != null && desc.leaderboards.enabled)
            {
                if (!string.Equals(lbProbe.endpoint?.Trim().TrimEnd('/'), desc.leaderboards.endpoint?.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                    report.AddError("descriptor_leaderboard_endpoint_mismatch", $"LeaderboardTrust.endpoint '{lbProbe.endpoint}' does not match descriptor '{desc.leaderboards.endpoint}'.");
                if (!string.Equals(lbProbe.boardPrefix?.Trim(), desc.leaderboards.boardPrefix?.Trim(), StringComparison.Ordinal))
                    report.AddError("descriptor_leaderboard_prefix_mismatch", $"LeaderboardTrust.boardPrefix '{lbProbe.boardPrefix}' does not match descriptor '{desc.leaderboards.boardPrefix}'.");
            }
        }

        private static void CheckLegacyOriginConflict(
            string legacyOrigin,
            string canonicalOrigin,
            string fieldName,
            string assetPath,
            PlayerServicesValidationReport report)
        {
            if (string.IsNullOrWhiteSpace(legacyOrigin))
                return;
            if (!string.Equals(NormalizeOrigin(legacyOrigin), NormalizeOrigin(canonicalOrigin), StringComparison.OrdinalIgnoreCase))
            {
                report.AddError("legacy_origin_conflict",
                    $"{fieldName} ('{legacyOrigin}') conflicts with ZeroEnginePlayerRoutingConfig ('{canonicalOrigin}'). Leave legacy field empty or match canonical origin.",
                    assetPath);
            }
        }

        private static void PopulateAnalyticsFromSerializedObject(SerializedObject so, PlayerServicesProjectSnapshot snap)
        {
            snap.AnalyticsEnabled = GetBool(so, "EnableAnalytics", true);
            snap.AnalyticsAppId = GetString(so, "appId");
            snap.AnalyticsServerUrl = GetString(so, "zgsServerUrl");
            snap.AnalyticsSecret = GetString(so, "zgsSecret");
            snap.AnalyticsUploadSecret = GetString(so, "zgsUploadSecret");
            snap.AnalyticsLegacyDirectOrigin = GetString(so, "zgsDirectOrigin");
            snap.AnalyticsLegacyEdgeOrigin = GetString(so, "zgsEdgeOrigin");
            snap.AnalyticsEnableDirectUploadV2 = GetBool(so, "enableDirectUploadV2", false);
            snap.AnalyticsExpectedCosBucketAppId = GetString(so, "expectedCosBucketAppId");
            snap.AnalyticsArtifactUploadDomain = GetString(so, "artifactUploadDomain", "prod");
            snap.AnalyticsCanaryUploadSecret = GetString(so, "canaryUploadSecret");
        }

        private static bool GetBool(SerializedObject so, string propName, bool fallback)
        {
            var p = so.FindProperty(propName);
            return p != null && p.propertyType == SerializedPropertyType.Boolean ? p.boolValue : fallback;
        }

        private static string GetString(SerializedObject so, string propName, string fallback = "")
        {
            var p = so.FindProperty(propName);
            return p != null && p.propertyType == SerializedPropertyType.String ? (p.stringValue ?? string.Empty) : fallback;
        }

        private static bool IsUnderResources(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return false;
            string norm = assetPath.Replace('\\', '/');
            return norm.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static List<string> DiscoverRoutingConfigPaths()
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. AssetDatabase type search (fast path when MonoScript type index is warm)
            foreach (string guid in AssetDatabase.FindAssets("t:ZeroEnginePlayerRoutingConfig"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsUnderResources(path))
                    found.Add(path.Replace('\\', '/'));
            }

            // 2. Runtime Resources.LoadAll fallback (immune to Unity 6 stale t:<Type> cache after UPM tarball upgrades
            //    or hand-authored YAML assets with blank m_EditorClassIdentifier)
            foreach (var asset in Resources.LoadAll<ZeroEnginePlayerRoutingConfig>(string.Empty))
            {
                if (asset == null) continue;
                string path = AssetDatabase.GetAssetPath(asset);
                if (IsUnderResources(path))
                    found.Add(path.Replace('\\', '/'));
            }

            // 3. Name-based AssetDatabase fallback verified by actual asset type
            foreach (string guid in AssetDatabase.FindAssets(ZeroEnginePlayerRoutingConfig.DefaultResourcePath))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!IsUnderResources(path) || !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (AssetDatabase.LoadAssetAtPath<ZeroEnginePlayerRoutingConfig>(path) != null)
                    found.Add(path.Replace('\\', '/'));
            }

            var list = found.ToList();
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        internal static List<string> DiscoverAnalyticsConfigPaths()
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string guid in AssetDatabase.FindAssets("t:ZGSAnalyticsConfig"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsUnderResources(path))
                    found.Add(path.Replace('\\', '/'));
            }

            var direct = Resources.Load<UnityEngine.Object>("ZGSAnalyticsConfig");
            if (direct != null && string.Equals(direct.GetType().Name, "ZGSAnalyticsConfig", StringComparison.Ordinal))
            {
                string path = AssetDatabase.GetAssetPath(direct);
                if (IsUnderResources(path))
                    found.Add(path.Replace('\\', '/'));
            }

            foreach (string guid in AssetDatabase.FindAssets("ZGSAnalyticsConfig"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!IsUnderResources(path) || !path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                    continue;
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                if (obj != null && string.Equals(obj.GetType().Name, "ZGSAnalyticsConfig", StringComparison.Ordinal))
                    found.Add(path.Replace('\\', '/'));
            }

            var list = found.ToList();
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        internal static List<string> DiscoverLeaderboardConfigPaths()
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string guid in AssetDatabase.FindAssets("LeaderboardTrust t:TextAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsUnderResources(path) &&
                    string.Equals(Path.GetFileName(path), "LeaderboardTrust.json", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(path.Replace('\\', '/'));
                }
            }

            var direct = Resources.Load<TextAsset>("LeaderboardTrust");
            if (direct != null)
            {
                string path = AssetDatabase.GetAssetPath(direct);
                if (IsUnderResources(path) &&
                    string.Equals(Path.GetFileName(path), "LeaderboardTrust.json", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(path.Replace('\\', '/'));
                }
            }

            var list = found.ToList();
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        private static bool IsValidPublicHttpsOrigin(string value)
        {
            if (!IsValidPublicHttpsUrl(value)) return false;
            var uri = new Uri(value.Trim());
            return string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/";
        }

        private static bool IsValidPublicHttpsUrl(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                return false;
            string host = uri.Host.ToLowerInvariant();
            if (string.IsNullOrEmpty(host) ||
                host == "localhost" ||
                host == "127.0.0.1" ||
                host == "example.com" ||
                host.EndsWith(".invalid", StringComparison.Ordinal) ||
                host.EndsWith(".example", StringComparison.Ordinal) ||
                host.Contains("placeholder", StringComparison.Ordinal))
                return false;
            return true;
        }

        private static bool IsPlaceholder(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return PlaceholderTokenRegex.IsMatch(value.Trim());
        }

        private static string NormalizeOrigin(string value) => (value ?? string.Empty).Trim().TrimEnd('/');

        private static bool DetectIdentityAuthProviderInLoadedAssemblies()
        {
            if (Type.GetType("ZeroEngine.Leaderboards.Steam.SteamLeaderboardProvider, ZeroEngine.Leaderboards.Steam", throwOnError: false) != null)
                return true;

            string[] interfaceNames =
            {
                "ZeroEngine.Leaderboards.Trusted.ILeaderboardIdentityAuthProvider, ZeroEngine.Leaderboards",
                "POB.Leaderboards.ILeaderboardWebAuthProvider, POB.Leaderboards",
            };
            foreach (string ifaceName in interfaceNames)
            {
                var iface = Type.GetType(ifaceName, throwOnError: false);
                if (iface == null) continue;
                foreach (var impl in TypeCache.GetTypesDerivedFrom(iface))
                {
                    if (impl != null && !impl.IsAbstract && !impl.IsInterface)
                        return true;
                }
            }
            return false;
        }
    }
}
