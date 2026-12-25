using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Project catalog listing all enabled <see cref="FestivalDefinitionAsset"/> entries.
    /// </summary>
    [CreateAssetMenu(fileName = "FestivalCatalog", menuName = "ZeroEngine/Festival/Festival Catalog")]
    public sealed class FestivalCatalogAsset : ScriptableObject
    {
        [SerializeField] private List<FestivalDefinitionAsset> festivals = new List<FestivalDefinitionAsset>();

        [Header("Clock & Anti-Tamper Policy")]
        [Tooltip("AllowOfflineWithAntiTamper blocks OS rollback and in-session clock jumps while letting genuine offline players see festivals; RequireVerifiedOnly requires platform or HTTP server time.")]
        [SerializeField] private FestivalOfflinePolicy offlinePolicy = FestivalOfflinePolicy.AllowOfflineWithAntiTamper;
        [Tooltip("LocalTime switches at the player's local midnight; FixedUtcOffset uses a fixed offset immune to OS timezone edits.")]
        [SerializeField] private FestivalTimezonePolicy timezonePolicy = FestivalTimezonePolicy.LocalTime;
        [Tooltip("Used only when TimezonePolicy is FixedUtcOffset (e.g. 480 for UTC+8, 0 for UTC).")]
        [Range(-720, 840)]
        [SerializeField] private int fixedUtcOffsetMinutes = 480;
        [Tooltip("Tolerance for small NTP / BIOS adjustments before flagging OS clock rollback.")]
        [Min(0)]
        [SerializeField] private int rollbackToleranceMinutes = 10;
        [Tooltip("Tolerance for OS clock drift during a single game session before flagging an in-session jump.")]
        [Min(0)]
        [SerializeField] private int inSessionDriftToleranceMinutes = 10;

        [Header("Generic HTTP Date Fallback (Platform-Agnostic)")]
        [Tooltip("When no platform server time is available (e.g. non-Steam / mobile / standalone), probe the HTTPS endpoints below for the RFC 1123 Date header.")]
        [SerializeField] private bool enableHttpDateCalibration = true;
        [Range(1, 10)]
        [SerializeField] private int httpTimeoutSeconds = 3;
        [Tooltip("Ordered HTTPS endpoints probed with HEAD requests (e.g. studio website / CDN / multi-region endpoints). Leave empty to skip network probing.")]
        [SerializeField] private List<string> httpDateEndpoints = new List<string>();

        public IReadOnlyList<FestivalDefinitionAsset> Festivals => festivals;
        public FestivalOfflinePolicy OfflinePolicy => offlinePolicy;
        public FestivalTimezonePolicy TimezonePolicy => timezonePolicy;
        public int FixedUtcOffsetMinutes => fixedUtcOffsetMinutes;
        public bool EnableHttpDateCalibration => enableHttpDateCalibration;
        public int HttpTimeoutSeconds => Mathf.Clamp(httpTimeoutSeconds, 1, 10);
        public IReadOnlyList<string> HttpDateEndpoints => httpDateEndpoints;

        public FestivalClockOptions ToClockOptions()
        {
            return new FestivalClockOptions
            {
                OfflinePolicy = offlinePolicy,
                TimezonePolicy = timezonePolicy,
                FixedUtcOffsetMinutes = fixedUtcOffsetMinutes,
                RollbackTolerance = TimeSpan.FromMinutes(Mathf.Max(0, rollbackToleranceMinutes)),
                InSessionDriftTolerance = TimeSpan.FromMinutes(Mathf.Max(0, inSessionDriftToleranceMinutes))
            };
        }

        public void ConfigureClockPolicyForScript(
            FestivalOfflinePolicy offline,
            FestivalTimezonePolicy timezone = FestivalTimezonePolicy.LocalTime,
            int utcOffsetMinutes = 480,
            bool enableHttpFallback = true,
            IEnumerable<string> endpoints = null,
            int timeoutSeconds = 3)
        {
            offlinePolicy = offline;
            timezonePolicy = timezone;
            fixedUtcOffsetMinutes = Mathf.Clamp(utcOffsetMinutes, -720, 840);
            enableHttpDateCalibration = enableHttpFallback;
            httpTimeoutSeconds = Mathf.Clamp(timeoutSeconds, 1, 10);
            httpDateEndpoints = endpoints != null ? new List<string>(endpoints) : new List<string>();
        }

        public List<FestivalRuleDefinition> BuildRuleDefinitions()
        {
            var list = new List<FestivalRuleDefinition>(festivals != null ? festivals.Count : 0);
            if (festivals == null)
                return list;

            for (int i = 0; i < festivals.Count; i++)
            {
                FestivalDefinitionAsset asset = festivals[i];
                if (asset == null || string.IsNullOrWhiteSpace(asset.FestivalId))
                    continue;
                list.Add(asset.ToRuleDefinition());
            }

            return list;
        }

        public bool TryGetDefinition(string festivalId, out FestivalDefinitionAsset asset)
        {
            asset = null;
            if (string.IsNullOrWhiteSpace(festivalId) || festivals == null)
                return false;

            string target = festivalId.Trim();
            for (int i = 0; i < festivals.Count; i++)
            {
                FestivalDefinitionAsset candidate = festivals[i];
                if (candidate != null && string.Equals(candidate.FestivalId, target, StringComparison.OrdinalIgnoreCase))
                {
                    asset = candidate;
                    return true;
                }
            }

            return false;
        }

        public bool ContainsFestivalId(string festivalId) => TryGetDefinition(festivalId, out _);

        public void SetFestivalsForScript(IEnumerable<FestivalDefinitionAsset> assets)
        {
            festivals = assets != null ? new List<FestivalDefinitionAsset>(assets) : new List<FestivalDefinitionAsset>();
        }
    }
}
