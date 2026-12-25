using System;
using UnityEngine;

namespace ZeroEngine.Preview
{
    /// <summary>
    /// Standalone per-feature ScriptableObject declaring one default-off feature gate and its isolated asset roots.
    /// Store one asset per feature folder so concurrent trunk work never contends on a single shared catalog file.
    /// </summary>
    [CreateAssetMenu(fileName = "FeatureGate", menuName = "ZeroEngine/Preview/Feature Gate")]
    public sealed class FeatureGateAsset : ScriptableObject
    {
        [SerializeField] private string id = string.Empty;
        [SerializeField] private string title = string.Empty;
        [SerializeField] private string group = "开发中";
        [SerializeField] private FeatureReleaseStage stage = FeatureReleaseStage.InDevelopment;
        [TextArea(2, 4)] [SerializeField] private string summary = string.Empty;
        [SerializeField] private string entrance = string.Empty;
        [SerializeField] private string productionBinding = string.Empty;
        [SerializeField] private string[] developmentAssetRoots = Array.Empty<string>();
        [SerializeField] private string[] permanentPaths = Array.Empty<string>();
        [SerializeField] private string[] adoptionChecks = Array.Empty<string>();

        public string Id => id;
        public string Title => title;
        public FeatureReleaseStage Stage => stage;

        /// <summary>
        /// Fail-closed runtime read. Returns false when unregistered or not yet promoted to Released
        /// unless explicitly overridden in an Editor development preview session.
        /// </summary>
        public bool IsEnabled => !string.IsNullOrEmpty(id) && FeatureGateRuntime.IsEnabled(id);

        public FeatureGateDescriptor ToDescriptor()
        {
            return new FeatureGateDescriptor(
                id,
                title,
                stage,
                group,
                summary,
                entrance,
                productionBinding,
                developmentAssetRoots,
                permanentPaths,
                adoptionChecks);
        }

        public PreviewFeature RegisterAndBind()
        {
            return FeatureGateRuntime.Gate(ToDescriptor());
        }

        internal void ConfigureForTests(
            string gateId,
            string gateTitle,
            FeatureReleaseStage gateStage = FeatureReleaseStage.InDevelopment,
            string gateGroup = "开发中",
            string gateSummary = "",
            string gateEntrance = "",
            string gateProductionBinding = "",
            string[] gateDevelopmentAssetRoots = null,
            string[] gatePermanentPaths = null,
            string[] gateAdoptionChecks = null)
        {
            id = gateId ?? string.Empty;
            title = gateTitle ?? string.Empty;
            stage = gateStage;
            group = gateGroup ?? string.Empty;
            summary = gateSummary ?? string.Empty;
            entrance = gateEntrance ?? string.Empty;
            productionBinding = gateProductionBinding ?? string.Empty;
            developmentAssetRoots = gateDevelopmentAssetRoots ?? Array.Empty<string>();
            permanentPaths = gatePermanentPaths ?? Array.Empty<string>();
            adoptionChecks = gateAdoptionChecks ?? Array.Empty<string>();
        }
    }
}
