using System;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ZeroEngine.PlayerRouting.Editor
{
    /// <summary>
    /// Public, zero-secret descriptor exported by zero-os
    /// (<c>infra/zgs/services/player-services/player-services.py render</c>)
    /// for one-click import into <c>Tools/ZeroEngine/Player Services/Setup</c>.
    /// </summary>
    [Serializable]
    public sealed class PlayerServicesDescriptor
    {
        public const int SupportedSchemaVersion = 1;

        public int schemaVersion = SupportedSchemaVersion;
        public string slug = string.Empty;
        public string appId = string.Empty;
        public string displayName = string.Empty;
        public string environment = PlayerRouteEnvironment.DefaultEnvironment;
        public RoutingDescriptor routing = new RoutingDescriptor();
        public AnalyticsDescriptor analytics = new AnalyticsDescriptor();
        public LeaderboardsDescriptor leaderboards = new LeaderboardsDescriptor();

        [Serializable]
        public sealed class RoutingDescriptor
        {
            public bool enabled = true;
            public string environment = PlayerRouteEnvironment.DefaultEnvironment;
            public string directOrigin = Unity.ZeroEnginePlayerRoutingConfig.DefaultDirectOrigin;
            public string edgeOrigin = Unity.ZeroEnginePlayerRoutingConfig.DefaultEdgeOrigin;
            public string[] allowedLogicalOrigins =
            {
                "https://zerogamestudio.com",
                "https://upload.zerogamestudio.com"
            };
            public string regionMode = "Auto";
        }

        [Serializable]
        public sealed class AnalyticsDescriptor
        {
            public bool enabled = true;
            public bool eventsEnabled = true;
            public bool feedbackEnabled = true;
            public bool crashEnabled = true;
            public string serverUrl = "https://upload.zerogamestudio.com";
            public bool enableDirectUploadV2;
            public string expectedCosBucketAppId = string.Empty;
            public string artifactUploadDomain = "prod";
        }

        [Serializable]
        public sealed class LeaderboardsDescriptor
        {
            public bool enabled;
            public string endpoint = string.Empty;
            public string boardPrefix = string.Empty;
            public string inputBoardPrefix = string.Empty;
            public bool collectEvidence;
            public string[] authProviders = Array.Empty<string>();
            public TestProfileDescriptor testProfile = new TestProfileDescriptor();
        }

        [Serializable]
        public sealed class TestProfileDescriptor
        {
            public bool enabled;
            public bool collectEvidence;
            public string boardPrefix = string.Empty;
            public string inputBoardPrefix = string.Empty;
        }

        private static readonly Regex ForbiddenDescriptorKeyRegex = new Regex(
            "\"(?:zgsSecret|zgsUploadSecret|canaryUploadSecret|runSigningKey|platformAuthKey|steamPublisherKey|steamWebApiKey|privateKey|cosSecretKey|cosSecretId|credentialsRef|signingKey)\"\\s*:",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex ForbiddenSecretMaterialRegex = new Regex(
            "(?:-----BEGIN\\s+[A-Z ]*PRIVATE\\s+KEY-----|\\bAKID[A-Za-z0-9]{16,}\\b|\\bAKIA[0-9A-Z]{16}\\b)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static bool TryParseJson(string json, out PlayerServicesDescriptor descriptor, out string error)
        {
            descriptor = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Descriptor JSON is empty.";
                return false;
            }

            if (ForbiddenDescriptorKeyRegex.IsMatch(json) || ForbiddenSecretMaterialRegex.IsMatch(json))
            {
                error = "Descriptor JSON contains forbidden secret or credential fields. Only public zero-secret descriptors may be imported.";
                return false;
            }

            try
            {
                var parsed = JsonUtility.FromJson<PlayerServicesDescriptor>(json);
                if (parsed == null)
                {
                    error = "Failed to parse descriptor JSON.";
                    return false;
                }

                if (parsed.schemaVersion != SupportedSchemaVersion)
                {
                    error = $"Unsupported descriptor schemaVersion={parsed.schemaVersion} (expected {SupportedSchemaVersion}).";
                    return false;
                }

                parsed.routing ??= new RoutingDescriptor();
                parsed.analytics ??= new AnalyticsDescriptor();
                parsed.leaderboards ??= new LeaderboardsDescriptor();
                parsed.leaderboards.testProfile ??= new TestProfileDescriptor();
                parsed.routing.allowedLogicalOrigins ??= Array.Empty<string>();
                parsed.leaderboards.authProviders ??= Array.Empty<string>();

                if (string.IsNullOrWhiteSpace(parsed.slug) || string.IsNullOrWhiteSpace(parsed.appId))
                {
                    error = "Descriptor must define both slug and appId.";
                    return false;
                }

                descriptor = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Invalid descriptor JSON: {ex.Message}";
                return false;
            }
        }

        public string ToJson(bool prettyPrint = true) => JsonUtility.ToJson(this, prettyPrint);
    }
}
