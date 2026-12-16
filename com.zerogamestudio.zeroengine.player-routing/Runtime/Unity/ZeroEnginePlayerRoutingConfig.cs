using System;
using UnityEngine;
using UnityEngine.Scripting;

namespace ZeroEngine.PlayerRouting.Unity
{
    /// <summary>
    /// Single physical ingress configuration for all ZeroEngine player-facing services
    /// (Analytics Events, Feedback/Crash Upload control plane, Leaderboards).
    /// Placed at Resources/ZeroEnginePlayerRoutingConfig.asset.
    /// </summary>
    [Preserve]
    [CreateAssetMenu(
        fileName = "ZeroEnginePlayerRoutingConfig",
        menuName = "ZeroEngine/Services/Player Routing Config")]
    public sealed class ZeroEnginePlayerRoutingConfig : ScriptableObject
    {
        public const string DefaultResourcePath = "ZeroEnginePlayerRoutingConfig";
        public const string DefaultDirectOrigin = "https://game-direct.zerogamestudio.com";
        public const string DefaultEdgeOrigin = "https://game-edge.zerogamestudio.com";

        public static readonly string[] DefaultAllowedLogicalOrigins =
        {
            "https://zerogamestudio.com",
            "https://upload.zerogamestudio.com"
        };

        [Header("Activation")]
        [Tooltip("Enable dual-entry player routing for allowlisted player services.")]
        public bool enabled = true;

        [Tooltip("Routing cooldown namespace (e.g. production, staging, canary).")]
        public string environment = PlayerRouteEnvironment.DefaultEnvironment;

        [Header("Physical Ingress Origins")]
        [Tooltip("China direct HTTPS origin (grey-cloud Shanghai entry).")]
        public string directOrigin = DefaultDirectOrigin;

        [Tooltip("Global Cloudflare Tunnel HTTPS origin.")]
        public string edgeOrigin = DefaultEdgeOrigin;

        [Header("Allowlisted Logical Origins")]
        [Tooltip("Only HTTPS requests targeting these logical origins are eligible for authority rewriting. COS presigned URLs are never rewritten.")]
        public string[] allowedLogicalOrigins =
        {
            "https://zerogamestudio.com",
            "https://upload.zerogamestudio.com"
        };

        [Header("Region Preference")]
        [Tooltip("Auto uses reliable OS region (CN -> Direct) with Simplified Chinese + UTC+8 weak fallback; ForceDirect/ForceEdge override for region-specific packages.")]
        public PlayerRouteRegionMode regionMode = PlayerRouteRegionMode.Auto;

        public bool TryBuildEndpoints(out PlayerRouteEndpoints endpoints, out string error)
        {
            endpoints = null;
            error = null;

            if (!enabled)
            {
                error = "disabled";
                return false;
            }

            try
            {
                PlayerRouteEnvironment.Normalize(environment);
                endpoints = new PlayerRouteEndpoints(directOrigin, edgeOrigin, allowedLogicalOrigins);
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }
    }
}
