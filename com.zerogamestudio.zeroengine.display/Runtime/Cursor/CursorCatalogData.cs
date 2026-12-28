using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Data-driven catalog defining independent cursor styles and cursor particle presets.
    /// Zero Odin, Addressables, or game-domain dependencies; host projects map asset keys via <see cref="ICursorAssetProvider"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "CursorCatalog", menuName = "ZeroEngine/Display/Cursor Catalog")]
    public sealed class CursorCatalogAsset : ScriptableObject
    {
        public const float MinimumAnimationFrameIntervalSeconds = 0.05f;

        [Header("Defaults")]
        [SerializeField] private string defaultStyleId = CursorBuiltInIds.SystemDefaultStyleId;
        [SerializeField] private string defaultParticlePresetId = CursorBuiltInIds.ParticleMatchCursorId;

        [Header("Setting Labels")]
        [SerializeField] private CursorLocalizedText styleSettingTitle = new CursorLocalizedText("Cursor Style");
        [SerializeField] private CursorLocalizedText particleSettingTitle = new CursorLocalizedText("Cursor Particles");

        [Header("Catalog Entries")]
        [SerializeField] private List<CursorStyleEntry> styles = new List<CursorStyleEntry>();
        [SerializeField] private List<CursorParticleEntry> particlePresets = new List<CursorParticleEntry>();

        public string DefaultStyleId => defaultStyleId ?? string.Empty;
        public string DefaultParticlePresetId => defaultParticlePresetId ?? string.Empty;
        public CursorLocalizedText StyleSettingTitle => styleSettingTitle;
        public CursorLocalizedText ParticleSettingTitle => particleSettingTitle;

        public IReadOnlyList<CursorStyleEntry> Styles =>
            styles ?? (IReadOnlyList<CursorStyleEntry>)Array.Empty<CursorStyleEntry>();

        public IReadOnlyList<CursorParticleEntry> ParticlePresets =>
            particlePresets ?? (IReadOnlyList<CursorParticleEntry>)Array.Empty<CursorParticleEntry>();

        public string GetStyleSettingTitle(string languageCode) =>
            styleSettingTitle?.Resolve(languageCode, "Cursor Style") ?? "Cursor Style";

        public string GetParticleSettingTitle(string languageCode) =>
            particleSettingTitle?.Resolve(languageCode, "Cursor Particles") ?? "Cursor Particles";

        public void ConfigureRuntime(
            string defaultStyle,
            string defaultParticlePreset,
            IEnumerable<CursorStyleEntry> styleEntries,
            IEnumerable<CursorParticleEntry> particleEntries,
            CursorLocalizedText styleTitle = null,
            CursorLocalizedText particleTitle = null)
        {
            defaultStyleId = defaultStyle ?? string.Empty;
            defaultParticlePresetId = defaultParticlePreset ?? string.Empty;
            if (styleTitle != null) styleSettingTitle = styleTitle;
            if (particleTitle != null) particleSettingTitle = particleTitle;
            styles = styleEntries != null ? new List<CursorStyleEntry>(styleEntries) : new List<CursorStyleEntry>();
            particlePresets = particleEntries != null ? new List<CursorParticleEntry>(particleEntries) : new List<CursorParticleEntry>();
        }

        public bool TryGetStyle(string styleId, out CursorStyleEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(styleId) && styles != null)
            {
                for (int i = 0; i < styles.Count; i++)
                {
                    CursorStyleEntry candidate = styles[i];
                    if (candidate != null && string.Equals(candidate.Id, styleId, StringComparison.Ordinal))
                    {
                        entry = candidate;
                        return true;
                    }
                }
            }

            entry = null;
            return false;
        }

        public bool TryGetSystemDefaultStyle(out CursorStyleEntry entry)
        {
            if (styles != null)
            {
                for (int i = 0; i < styles.Count; i++)
                {
                    CursorStyleEntry candidate = styles[i];
                    if (candidate != null && candidate.UseSystemCursor)
                    {
                        entry = candidate;
                        return true;
                    }
                }
            }

            entry = null;
            return false;
        }

        public bool TryResolveStyle(string styleId, out CursorStyleEntry entry)
        {
            if (!ValidateConfiguration(out _))
            {
                entry = null;
                return false;
            }

            return TryGetStyle(styleId, out entry) || TryGetStyle(defaultStyleId, out entry);
        }

        public bool TryGetParticlePreset(string presetId, out CursorParticleEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(presetId) && particlePresets != null)
            {
                for (int i = 0; i < particlePresets.Count; i++)
                {
                    CursorParticleEntry candidate = particlePresets[i];
                    if (candidate != null && string.Equals(candidate.Id, presetId, StringComparison.Ordinal))
                    {
                        entry = candidate;
                        return true;
                    }
                }
            }

            entry = null;
            return false;
        }

        public bool TryGetDisabledParticlePreset(out CursorParticleEntry entry)
        {
            if (particlePresets != null)
            {
                for (int i = 0; i < particlePresets.Count; i++)
                {
                    CursorParticleEntry candidate = particlePresets[i];
                    if (candidate != null && candidate.IsDisabledPreset)
                    {
                        entry = candidate;
                        return true;
                    }
                }
            }

            entry = null;
            return false;
        }

        public bool ValidateConfiguration(out string reason)
        {
            List<string> errors = ValidateDetailed();
            if (errors.Count == 0)
            {
                reason = string.Empty;
                return true;
            }

            reason = errors[0];
            return false;
        }

        public List<string> ValidateDetailed()
        {
            var errors = new List<string>();
            if (styles == null || styles.Count == 0)
            {
                errors.Add("style list is empty");
                return errors;
            }

            var styleIds = new HashSet<string>(StringComparer.Ordinal);
            int systemCursorCount = 0;
            for (int i = 0; i < styles.Count; i++)
            {
                CursorStyleEntry entry = styles[i];
                if (entry == null)
                {
                    errors.Add($"style list contains a null entry at index {i}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(entry.Id) || !styleIds.Add(entry.Id))
                    errors.Add($"style ID is empty or duplicated: '{entry.Id}'");

                if (entry.DisplayName == null)
                    errors.Add($"style '{entry.Id}' display name is missing");
                else if (!entry.DisplayName.Validate(out string nameReason))
                    errors.Add($"style '{entry.Id}' display name is invalid: {nameReason}");

                if (entry.UseSystemCursor)
                {
                    systemCursorCount++;
                }
                else
                {
                    if (!entry.HasValidBaseFrameSource)
                        errors.Add($"style '{entry.Id}' has no valid direct frame or asset key");
                    if (!IsFiniteNonNegativeHotspot(entry.Hotspot))
                        errors.Add($"style '{entry.Id}' hotspot is not finite or is negative");
                    if (!IsFiniteNonNegative(entry.FrameInterval))
                        errors.Add($"style '{entry.Id}' frameInterval is not finite");
                }

                IReadOnlyList<CursorStateFrameOverride> overrides = entry.StateOverrides;
                var seenStates = new HashSet<CursorSemanticState>();
                for (int s = 0; s < overrides.Count; s++)
                {
                    CursorStateFrameOverride stateOverride = overrides[s];
                    if (stateOverride == null)
                    {
                        errors.Add($"style '{entry.Id}' contains a null state override");
                        continue;
                    }

                    if (!seenStates.Add(stateOverride.State))
                        errors.Add($"style '{entry.Id}' duplicates state override '{stateOverride.State}'");
                    if (!stateOverride.HasValidBaseFrameSource)
                        errors.Add($"style '{entry.Id}' state override '{stateOverride.State}' has no valid frame source");
                    if (!IsFiniteNonNegativeHotspot(stateOverride.Hotspot))
                        errors.Add($"style '{entry.Id}' state override '{stateOverride.State}' hotspot is invalid");
                }
            }

            if (!styleIds.Contains(defaultStyleId ?? string.Empty))
                errors.Add($"default style ID does not exist: '{defaultStyleId}'");

            if (systemCursorCount != 1)
                errors.Add($"expected exactly one system cursor entry, found {systemCursorCount}");

            // Validate independent particle presets (optional list, validated strictly when present)
            var particleIds = new HashSet<string>(StringComparer.Ordinal);
            if (particlePresets != null && particlePresets.Count > 0)
            {
                int disabledCount = 0;
                int followCount = 0;
                for (int i = 0; i < particlePresets.Count; i++)
                {
                    CursorParticleEntry preset = particlePresets[i];
                    if (preset == null)
                    {
                        errors.Add($"particle preset list contains a null entry at index {i}");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(preset.Id) || !particleIds.Add(preset.Id))
                        errors.Add($"particle preset ID is empty or duplicated: '{preset.Id}'");

                    if (preset.DisplayName == null)
                        errors.Add($"particle preset '{preset.Id}' display name is missing");
                    else if (!preset.DisplayName.Validate(out string nameReason))
                        errors.Add($"particle preset '{preset.Id}' display name is invalid: {nameReason}");

                    if (preset.IsDisabledPreset && preset.FollowActiveCursorStyle)
                        errors.Add($"particle preset '{preset.Id}' cannot be both disabled and follow-cursor");

                    if (preset.IsDisabledPreset)
                    {
                        disabledCount++;
                    }
                    else if (preset.FollowActiveCursorStyle)
                    {
                        followCount++;
                    }
                    else
                    {
                        if (preset.Profile == null)
                            errors.Add($"particle preset '{preset.Id}' profile is missing");
                        else if (!preset.Profile.Validate(out string profileReason))
                            errors.Add($"particle preset '{preset.Id}' profile is invalid: {profileReason}");
                    }
                }

                if (disabledCount > 1)
                    errors.Add($"expected at most one disabled particle preset, found {disabledCount}");
                if (followCount > 1)
                    errors.Add($"expected at most one follow-cursor particle preset, found {followCount}");

                if (!string.IsNullOrWhiteSpace(defaultParticlePresetId) && !particleIds.Contains(defaultParticlePresetId))
                    errors.Add($"default particle preset ID does not exist: '{defaultParticlePresetId}'");

                for (int i = 0; i < styles.Count; i++)
                {
                    CursorStyleEntry style = styles[i];
                    if (style == null || string.IsNullOrWhiteSpace(style.DefaultParticlePresetId))
                        continue;

                    if (!particleIds.Contains(style.DefaultParticlePresetId))
                    {
                        errors.Add($"style '{style.Id}' references unknown defaultParticlePresetId '{style.DefaultParticlePresetId}'");
                    }
                    else if (TryGetParticlePreset(style.DefaultParticlePresetId, out CursorParticleEntry target) &&
                             target.FollowActiveCursorStyle)
                    {
                        errors.Add($"style '{style.Id}' defaultParticlePresetId cannot point to a follow-cursor preset");
                    }
                }
            }

            if (styleSettingTitle == null)
                errors.Add("style setting title is missing");
            else if (!styleSettingTitle.Validate(out string styleTitleReason))
                errors.Add($"style setting title is invalid: {styleTitleReason}");

            if (particleSettingTitle == null)
                errors.Add("particle setting title is missing");
            else if (!particleSettingTitle.Validate(out string particleTitleReason))
                errors.Add($"particle setting title is invalid: {particleTitleReason}");

            return errors;
        }

        public static bool IsFiniteNonNegativeHotspot(Vector2 hotspot)
        {
            return IsFiniteNonNegative(hotspot.x) && IsFiniteNonNegative(hotspot.y);
        }

        public static bool IsHotspotWithinFrame(Vector2 hotspot, Texture2D frame)
        {
            return frame != null &&
                   IsFiniteNonNegativeHotspot(hotspot) &&
                   hotspot.x < frame.width &&
                   hotspot.y < frame.height;
        }

        public static bool HasValidAnimation(IReadOnlyList<Texture2D> animationFrames, float frameInterval)
        {
            if (animationFrames == null ||
                animationFrames.Count < 2 ||
                float.IsNaN(frameInterval) ||
                float.IsInfinity(frameInterval) ||
                frameInterval < MinimumAnimationFrameIntervalSeconds)
            {
                return false;
            }

            Texture2D firstFrame = animationFrames[0];
            if (firstFrame == null)
                return false;

            for (int i = 1; i < animationFrames.Count; i++)
            {
                Texture2D frame = animationFrames[i];
                if (frame == null || frame.width != firstFrame.width || frame.height != firstFrame.height)
                    return false;
            }

            return true;
        }

        private static bool IsFiniteNonNegative(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f;
    }

    /// <summary>
    /// Authoring entry for one selectable cursor visual style.
    /// </summary>
    [Serializable]
    public sealed class CursorStyleEntry
    {
        [SerializeField] private string id = string.Empty;
        [SerializeField] private string category = string.Empty;
        [SerializeField] private CursorLocalizedText displayName = new CursorLocalizedText();
        [SerializeField] private bool useSystemCursor;
        [SerializeField] private string defaultParticlePresetId = string.Empty;
        [SerializeField] private string[] frameAssetKeys = Array.Empty<string>();
        [SerializeField] private Texture2D[] directFrames = Array.Empty<Texture2D>();
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float frameInterval = 0.12f;
        [SerializeField] private Vector2 hotspot;
        [SerializeField] private string previewAssetKey = string.Empty;
        [SerializeField] private List<CursorStateFrameOverride> stateOverrides = new List<CursorStateFrameOverride>();
        [SerializeField] private CursorUnlockRule unlockRule = new CursorUnlockRule();

        public CursorStyleEntry()
        {
        }

        public CursorStyleEntry(
            string id,
            CursorLocalizedText displayName,
            bool useSystemCursor = false,
            string[] frameAssetKeys = null,
            Texture2D[] directFrames = null,
            float frameInterval = 0.12f,
            Vector2 hotspot = default,
            string defaultParticlePresetId = "",
            string category = "",
            CursorUnlockRule unlockRule = null,
            List<CursorStateFrameOverride> stateOverrides = null,
            string previewAssetKey = "")
        {
            this.id = id ?? string.Empty;
            this.displayName = displayName ?? new CursorLocalizedText(id ?? string.Empty);
            this.useSystemCursor = useSystemCursor;
            this.frameAssetKeys = frameAssetKeys ?? Array.Empty<string>();
            this.directFrames = directFrames ?? Array.Empty<Texture2D>();
            this.frameInterval = frameInterval;
            this.hotspot = hotspot;
            this.defaultParticlePresetId = defaultParticlePresetId ?? string.Empty;
            this.category = category ?? string.Empty;
            this.unlockRule = unlockRule ?? new CursorUnlockRule();
            this.stateOverrides = stateOverrides ?? new List<CursorStateFrameOverride>();
            this.previewAssetKey = previewAssetKey ?? string.Empty;
        }

        public string Id => id ?? string.Empty;
        public string Category => category ?? string.Empty;
        public CursorLocalizedText DisplayName => displayName;
        public bool UseSystemCursor => useSystemCursor;
        public string DefaultParticlePresetId => defaultParticlePresetId ?? string.Empty;
        public IReadOnlyList<string> FrameAssetKeys => frameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Texture2D> DirectFrames => directFrames ?? Array.Empty<Texture2D>();
        public float FrameInterval => frameInterval;
        public Vector2 Hotspot => hotspot;
        public string PreviewAssetKey =>
            !string.IsNullOrWhiteSpace(previewAssetKey)
                ? previewAssetKey
                : (frameAssetKeys != null && frameAssetKeys.Length > 0 ? frameAssetKeys[0] ?? string.Empty : string.Empty);

        public IReadOnlyList<CursorStateFrameOverride> StateOverrides =>
            stateOverrides ?? (IReadOnlyList<CursorStateFrameOverride>)Array.Empty<CursorStateFrameOverride>();

        public CursorUnlockRule UnlockRule => unlockRule;

        public bool HasDirectBaseFrame => directFrames != null && directFrames.Length > 0 && directFrames[0] != null;

        public bool HasAssetKeyBaseFrame =>
            frameAssetKeys != null && frameAssetKeys.Length > 0 && !string.IsNullOrWhiteSpace(frameAssetKeys[0]);

        public bool HasValidBaseFrameSource => HasDirectBaseFrame || HasAssetKeyBaseFrame;

        public string GetDisplayName(string languageCode) =>
            displayName?.Resolve(languageCode, Id) ?? Id;

        public bool TryGetStateOverride(CursorSemanticState state, out CursorStateFrameOverride result)
        {
            if (state != CursorSemanticState.Default && stateOverrides != null)
            {
                for (int i = 0; i < stateOverrides.Count; i++)
                {
                    CursorStateFrameOverride candidate = stateOverrides[i];
                    if (candidate != null && candidate.State == state)
                    {
                        result = candidate;
                        return true;
                    }
                }
            }

            result = null;
            return false;
        }
    }

    /// <summary>
    /// Optional per-semantic-state frame override for a cursor style (for example Aim reticle or Pressed frame).
    /// </summary>
    [Serializable]
    public sealed class CursorStateFrameOverride
    {
        [SerializeField] private CursorSemanticState state = CursorSemanticState.Aim;
        [SerializeField] private string[] frameAssetKeys = Array.Empty<string>();
        [SerializeField] private Texture2D[] directFrames = Array.Empty<Texture2D>();
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float frameInterval = 0.12f;
        [SerializeField] private Vector2 hotspot;

        public CursorStateFrameOverride()
        {
        }

        public CursorStateFrameOverride(
            CursorSemanticState state,
            string[] frameAssetKeys = null,
            Texture2D[] directFrames = null,
            float frameInterval = 0.12f,
            Vector2 hotspot = default)
        {
            this.state = state;
            this.frameAssetKeys = frameAssetKeys ?? Array.Empty<string>();
            this.directFrames = directFrames ?? Array.Empty<Texture2D>();
            this.frameInterval = frameInterval;
            this.hotspot = hotspot;
        }

        public CursorSemanticState State => state;
        public IReadOnlyList<string> FrameAssetKeys => frameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Texture2D> DirectFrames => directFrames ?? Array.Empty<Texture2D>();
        public float FrameInterval => frameInterval;
        public Vector2 Hotspot => hotspot;

        public bool HasDirectBaseFrame => directFrames != null && directFrames.Length > 0 && directFrames[0] != null;

        public bool HasAssetKeyBaseFrame =>
            frameAssetKeys != null && frameAssetKeys.Length > 0 && !string.IsNullOrWhiteSpace(frameAssetKeys[0]);

        public bool HasValidBaseFrameSource => HasDirectBaseFrame || HasAssetKeyBaseFrame;
    }

    /// <summary>
    /// Independent selectable cursor particle preset entry (supports Disabled, MatchCursor, or custom profile + sprite).
    /// </summary>
    [Serializable]
    public sealed class CursorParticleEntry
    {
        [SerializeField] private string id = string.Empty;
        [SerializeField] private string category = string.Empty;
        [SerializeField] private CursorLocalizedText displayName = new CursorLocalizedText();
        [SerializeField] private bool isDisabledPreset;
        [SerializeField] private bool followActiveCursorStyle;
        [SerializeField] private string spriteAssetKey = string.Empty;
        [SerializeField] private Sprite directSprite;
        [SerializeField] private CursorParticleProfile profile = new CursorParticleProfile();
        [SerializeField] private CursorUnlockRule unlockRule = new CursorUnlockRule();

        public CursorParticleEntry()
        {
        }

        public CursorParticleEntry(
            string id,
            CursorLocalizedText displayName,
            bool isDisabledPreset = false,
            bool followActiveCursorStyle = false,
            CursorParticleProfile profile = null,
            string spriteAssetKey = "",
            Sprite directSprite = null,
            string category = "",
            CursorUnlockRule unlockRule = null)
        {
            this.id = id ?? string.Empty;
            this.displayName = displayName ?? new CursorLocalizedText(id ?? string.Empty);
            this.isDisabledPreset = isDisabledPreset;
            this.followActiveCursorStyle = followActiveCursorStyle;
            this.profile = profile ?? new CursorParticleProfile();
            this.spriteAssetKey = spriteAssetKey ?? string.Empty;
            this.directSprite = directSprite;
            this.category = category ?? string.Empty;
            this.unlockRule = unlockRule ?? new CursorUnlockRule();
        }

        public string Id => id ?? string.Empty;
        public string Category => category ?? string.Empty;
        public CursorLocalizedText DisplayName => displayName;
        public bool IsDisabledPreset => isDisabledPreset;
        public bool FollowActiveCursorStyle => followActiveCursorStyle;
        public string SpriteAssetKey => spriteAssetKey ?? string.Empty;
        public Sprite DirectSprite => directSprite;
        public CursorParticleProfile Profile => profile;
        public CursorUnlockRule UnlockRule => unlockRule;

        public string GetDisplayName(string languageCode) =>
            displayName?.Resolve(languageCode, Id) ?? Id;
    }

    /// <summary>
    /// Simulation and appearance parameters for cursor particle trails and click bursts.
    /// </summary>
    [Serializable]
    public sealed class CursorParticleProfile
    {
        [SerializeField] private bool enabled = true;
        [SerializeField] private Color primaryColor = Color.white;
        [SerializeField] private Color secondaryColor = Color.white;
        [SerializeField] private Color burstAccentColor = Color.white;
        [SerializeField, Min(0.01f)] private float spawnInterval = 0.09f;
        [SerializeField, Min(0.05f)] private float lifetime = 0.55f;
        [SerializeField, Min(0.5f)] private float minSize = 5f;
        [SerializeField, Min(0.5f)] private float maxSize = 10f;
        [SerializeField, Min(0.1f)] private float heightMultiplier = 1f;
        [SerializeField] private Vector2 minVelocity = new Vector2(-14f, -8f);
        [SerializeField] private Vector2 maxVelocity = new Vector2(14f, 22f);
        [SerializeField] private float gravity = -10f;
        [SerializeField] private float drift = 6f;
        [SerializeField, Min(0f)] private float jitter = 3f;
        [SerializeField] private Vector2 offset;
        [SerializeField, Min(0f)] private float endSizeMultiplier = 0.2f;
        [SerializeField] private float startRotation;
        [SerializeField, Min(0f)] private float rotationJitter = 45f;
        [SerializeField, Min(0f)] private float maxRotationSpeed = 60f;
        [SerializeField, Range(0f, 1f)] private float fadeInFraction = 0.12f;
        [SerializeField, Range(0f, 4f)] private float speedEmissionBoost = 1.8f;
        [SerializeField, Range(0f, 1f)] private float idleSpawnMultiplier = 0.4f;
        [SerializeField, Range(0, 12)] private int clickBurstCount = 6;
        [SerializeField, Min(0f)] private float clickBurstSpeed = 75f;
        [SerializeField] private bool alignToVelocity;

        public bool Enabled { get => enabled; set => enabled = value; }
        public Color PrimaryColor { get => primaryColor; set => primaryColor = value; }
        public Color SecondaryColor { get => secondaryColor; set => secondaryColor = value; }
        public Color BurstAccentColor { get => burstAccentColor; set => burstAccentColor = value; }
        public float SpawnInterval { get => spawnInterval; set => spawnInterval = value; }
        public float Lifetime { get => lifetime; set => lifetime = value; }
        public float MinSize { get => minSize; set => minSize = value; }
        public float MaxSize { get => maxSize; set => maxSize = value; }
        public float HeightMultiplier { get => heightMultiplier; set => heightMultiplier = value; }
        public Vector2 MinVelocity { get => minVelocity; set => minVelocity = value; }
        public Vector2 MaxVelocity { get => maxVelocity; set => maxVelocity = value; }
        public float Gravity { get => gravity; set => gravity = value; }
        public float Drift { get => drift; set => drift = value; }
        public float Jitter { get => jitter; set => jitter = value; }
        public Vector2 Offset { get => offset; set => offset = value; }
        public float EndSizeMultiplier { get => endSizeMultiplier; set => endSizeMultiplier = value; }
        public float StartRotation { get => startRotation; set => startRotation = value; }
        public float RotationJitter { get => rotationJitter; set => rotationJitter = value; }
        public float MaxRotationSpeed { get => maxRotationSpeed; set => maxRotationSpeed = value; }
        public float FadeInFraction { get => fadeInFraction; set => fadeInFraction = value; }
        public float SpeedEmissionBoost { get => speedEmissionBoost; set => speedEmissionBoost = value; }
        public float IdleSpawnMultiplier { get => idleSpawnMultiplier; set => idleSpawnMultiplier = value; }
        public int ClickBurstCount { get => clickBurstCount; set => clickBurstCount = value; }
        public float ClickBurstSpeed { get => clickBurstSpeed; set => clickBurstSpeed = value; }
        public bool AlignToVelocity { get => alignToVelocity; set => alignToVelocity = value; }

        public bool Validate(out string reason)
        {
            if (float.IsNaN(spawnInterval) || float.IsInfinity(spawnInterval) || spawnInterval <= 0f)
            {
                reason = "spawnInterval must be positive";
                return false;
            }

            if (float.IsNaN(lifetime) || float.IsInfinity(lifetime) || lifetime <= 0f)
            {
                reason = "lifetime must be positive";
                return false;
            }

            if (float.IsNaN(minSize) || float.IsNaN(maxSize) || minSize <= 0f || maxSize < minSize)
            {
                reason = "size range is invalid";
                return false;
            }

            if (float.IsNaN(heightMultiplier) || heightMultiplier <= 0f)
            {
                reason = "heightMultiplier must be positive";
                return false;
            }

            if (clickBurstCount < 0 || clickBurstSpeed < 0f || speedEmissionBoost < 0f || idleSpawnMultiplier < 0f)
            {
                reason = "burst or emission modulation values cannot be negative";
                return false;
            }

            reason = string.Empty;
            return true;
        }
    }
}
