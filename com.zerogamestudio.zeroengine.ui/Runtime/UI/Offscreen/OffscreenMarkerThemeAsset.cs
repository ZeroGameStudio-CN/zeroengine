using UnityEngine;

namespace ZeroEngine.UI.Offscreen
{
    /// <summary>
    /// Designer-facing ScriptableObject theme asset for <see cref="OffscreenMarkerOverlay"/>.
    /// Pick any built-in <see cref="OffscreenMarkerPreset"/> directly, or enable <see cref="useCustomOverrides"/>
    /// to customize colors, sizes, edge-glow curves, or artist sprites. Changing the preset cleanly re-bases
    /// defaults unless custom overrides are explicitly retained.
    /// </summary>
    [CreateAssetMenu(fileName = "OffscreenMarkerTheme", menuName = "ZeroEngine/UI/Offscreen Marker Theme")]
    public sealed class OffscreenMarkerThemeAsset : ScriptableObject
    {
        [SerializeField] private OffscreenMarkerPreset preset = OffscreenMarkerPreset.SciFiTactical;
        [SerializeField] private bool useCustomOverrides;
        [SerializeField] private OffscreenMarkerTheme customTheme = OffscreenMarkerTheme.CreatePreset(OffscreenMarkerPreset.SciFiTactical);
        [SerializeField, HideInInspector] private OffscreenMarkerPreset lastSyncedPreset = OffscreenMarkerPreset.SciFiTactical;

        public OffscreenMarkerPreset Preset => preset;
        public bool UseCustomOverrides => useCustomOverrides;

        public OffscreenMarkerTheme BuildRuntimeTheme()
        {
            if (!useCustomOverrides || customTheme == null)
                return OffscreenMarkerTheme.CreatePreset(preset);

            var copy = customTheme.Clone();
            copy.Preset = preset;
            return copy;
        }

        [ContextMenu("Reset Custom Overrides To Selected Preset")]
        public void ResetOverridesToPreset()
        {
            customTheme = OffscreenMarkerTheme.CreatePreset(preset);
            lastSyncedPreset = preset;
        }

        private void OnValidate()
        {
            if (customTheme == null || (!useCustomOverrides && lastSyncedPreset != preset))
            {
                customTheme = OffscreenMarkerTheme.CreatePreset(preset);
                lastSyncedPreset = preset;
            }
            else if (useCustomOverrides && lastSyncedPreset != preset)
            {
                // Keep explicit sprite overrides when switching base preset, re-basing style parameters cleanly.
                var guideOverride = customTheme.GuidanceArrowSpriteOverride;
                var teammateOverride = customTheme.TeammateArrowSpriteOverride;
                var teammateDownedOverride = customTheme.TeammateDownedArrowSpriteOverride;
                var alertOverride = customTheme.AlertArrowSpriteOverride;
                var parryOverride = customTheme.AlertParryableSpriteOverride;
                var unparryOverride = customTheme.AlertUnparryableSpriteOverride;
                var rangedOverride = customTheme.AlertRangedSpriteOverride;
                var frameOverride = customTheme.IconFrameSpriteOverride;
                var matOverride = customTheme.EdgeGlowMaterialTemplate;

                customTheme = OffscreenMarkerTheme.CreatePreset(preset);
                customTheme.GuidanceArrowSpriteOverride = guideOverride;
                customTheme.TeammateArrowSpriteOverride = teammateOverride;
                customTheme.TeammateDownedArrowSpriteOverride = teammateDownedOverride;
                customTheme.AlertArrowSpriteOverride = alertOverride;
                customTheme.AlertParryableSpriteOverride = parryOverride;
                customTheme.AlertUnparryableSpriteOverride = unparryOverride;
                customTheme.AlertRangedSpriteOverride = rangedOverride;
                customTheme.IconFrameSpriteOverride = frameOverride;
                customTheme.EdgeGlowMaterialTemplate = matOverride;
                lastSyncedPreset = preset;
            }
        }
    }
}
