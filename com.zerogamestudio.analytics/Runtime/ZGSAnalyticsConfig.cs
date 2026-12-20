using UnityEngine;

namespace ZGS.Analytics
{
    [CreateAssetMenu(fileName = "ZGSAnalyticsConfig", menuName = "ZeroEngine/Services/Analytics/Analytics Config")]
    public class ZGSAnalyticsConfig : ScriptableObject
    {
        [Header("General Settings")]
        [Tooltip("Enable automated analytics")]
        public bool EnableAnalytics = true;
        
        [Tooltip("Application/Game Identifier for multi-game analytics (canonical ASCII e.g. POB, LLS)")]
        public string appId = "";

        [Tooltip("Distribution channel: steam, epic, appstore, googleplay, taptap, nintendo, psn, xbox, direct, editor, other (empty auto-detects)")]
        public string storeChannel = "";

        [Tooltip("Batch flush interval in seconds (default 10s)")]
        public float batchFlushIntervalSeconds = 10f;

        [Tooltip("Explicit lossy fallback for restricted consoles without an approved cache adapter (unsent events lost on kill)")]
        public bool useMemoryOnlyEventStore = false;

        [Tooltip("Enable debug logging in Editor")]
        public bool debugMode = true;

        [Header("ZGS Server Settings")]
        [Tooltip("Your FastAPI analytics server URL (events + uploads)")]
        public string zgsServerUrl = "";
        [Tooltip("App-specific v2 event credential for players. Editor delivery requires explicit opt-in.")]
        public string zgsSecret = "";

        [Tooltip("Independent feedback upload credential. Leave empty to disable attachment uploads.")]
        public string zgsUploadSecret = "";

        [Header("Dual-Entry Player Routing (Optional)")]
        [Tooltip("China direct HTTPS origin (e.g. https://game-direct.zerogamestudio.com)")]
        public string zgsDirectOrigin = "";
        [Tooltip("Global Cloudflare Tunnel HTTPS origin (e.g. https://game-edge.zerogamestudio.com)")]
        public string zgsEdgeOrigin = "";

        [Header("COS Direct Upload v2 (Optional)")]
        [Tooltip("Enable v2 direct-to-COS upload engine with controlled <= 15 MiB v1 fallback")]
        public bool enableDirectUploadV2 = true;
        [Tooltip("Exact COS <bucket>-<appid> expected for presigned PUT validation (empty keeps legacy /upload)")]
        public string expectedCosBucketAppId = "";
        [Tooltip("Target upload domain: prod (default) or canary")]
        public string artifactUploadDomain = "prod";
        [Tooltip("Optional canary-only upload secret (never sent to production domain)")]
        public string canaryUploadSecret = "";
    }
}

