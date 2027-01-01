using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    [CreateAssetMenu(fileName = "CursorCatalog", menuName = "ZeroEngine/Display/Cursor Catalog")]
    public sealed class CursorCatalogAsset : ScriptableObject
    {
        public const float MinimumAnimationFrameIntervalSeconds = 0.05f;

        [Header("Defaults")]
        [SerializeField] private string defaultStyleId = CursorBuiltInIds.SystemDefaultStyleId;
        [SerializeField] private string defaultParticlePresetId = CursorBuiltInIds.ParticleMatchCursorId;
        [SerializeField] private string defaultAccessoryId = CursorBuiltInIds.AccessoryNoneId;
        [SerializeField] private bool requirePixelPerfect;

        [Header("Setting Labels")]
        [SerializeField] private CursorLocalizedText tabSettingTitle = new CursorLocalizedText("Cursor");
        [SerializeField] private CursorLocalizedText styleSettingTitle = new CursorLocalizedText("Cursor Style");
        [SerializeField] private CursorLocalizedText particleSettingTitle = new CursorLocalizedText("Cursor Particles");
        [SerializeField] private CursorLocalizedText accessorySettingTitle = new CursorLocalizedText("Cursor Accessory");
        [SerializeField] private CursorLocalizedText animationSettingTitle = new CursorLocalizedText("Cursor Animation");
        [SerializeField] private CursorLocalizedText elasticitySettingTitle = new CursorLocalizedText("Accessory Physics");

        [Header("Catalog Entries")]
        [SerializeField] private List<CursorStyleEntry> styles = new List<CursorStyleEntry>();
        [SerializeField] private List<CursorParticleEntry> particlePresets = new List<CursorParticleEntry>();
        [SerializeField] private List<CursorAccessoryEntry> accessories = new List<CursorAccessoryEntry>();

        [NonSerialized] private bool _validationCached;
        [NonSerialized] private bool _cachedValidationOk;
        [NonSerialized] private string _cachedValidationError = string.Empty;

        public string DefaultStyleId => defaultStyleId ?? string.Empty;
        public string DefaultParticlePresetId => defaultParticlePresetId ?? string.Empty;
        public string DefaultAccessoryId => defaultAccessoryId ?? string.Empty;
        public bool RequirePixelPerfect => requirePixelPerfect;
        public CursorLocalizedText TabSettingTitle => tabSettingTitle;
        public CursorLocalizedText StyleSettingTitle => styleSettingTitle;
        public CursorLocalizedText ParticleSettingTitle => particleSettingTitle;
        public CursorLocalizedText AccessorySettingTitle => accessorySettingTitle;
        public CursorLocalizedText AnimationSettingTitle => animationSettingTitle;
        public CursorLocalizedText ElasticitySettingTitle => elasticitySettingTitle;
        public IReadOnlyList<CursorStyleEntry> Styles => styles ?? (IReadOnlyList<CursorStyleEntry>)Array.Empty<CursorStyleEntry>();
        public IReadOnlyList<CursorParticleEntry> ParticlePresets => particlePresets ?? (IReadOnlyList<CursorParticleEntry>)Array.Empty<CursorParticleEntry>();
        public IReadOnlyList<CursorAccessoryEntry> Accessories => accessories ?? (IReadOnlyList<CursorAccessoryEntry>)Array.Empty<CursorAccessoryEntry>();

        public string GetTabSettingTitle(string languageCode) => tabSettingTitle?.Resolve(languageCode, "Cursor") ?? "Cursor";
        public string GetStyleSettingTitle(string languageCode) => styleSettingTitle?.Resolve(languageCode, "Cursor Style") ?? "Cursor Style";
        public string GetParticleSettingTitle(string languageCode) => particleSettingTitle?.Resolve(languageCode, "Cursor Particles") ?? "Cursor Particles";
        public string GetAccessorySettingTitle(string languageCode) => accessorySettingTitle?.Resolve(languageCode, "Cursor Accessory") ?? "Cursor Accessory";
        public string GetAnimationSettingTitle(string languageCode) => animationSettingTitle?.Resolve(languageCode, "Cursor Animation") ?? "Cursor Animation";
        public string GetElasticitySettingTitle(string languageCode) => elasticitySettingTitle?.Resolve(languageCode, "Accessory Physics") ?? "Accessory Physics";

        public void InvalidateValidationCache() => _validationCached = false;
        private void OnValidate() => _validationCached = false;

        public void ConfigureRuntime(
            string defaultStyle, string defaultParticlePreset,
            IEnumerable<CursorStyleEntry> styleEntries, IEnumerable<CursorParticleEntry> particleEntries,
            CursorLocalizedText styleTitle = null, CursorLocalizedText particleTitle = null) =>
            ConfigureRuntime(defaultStyle, defaultParticlePreset, CursorBuiltInIds.AccessoryNoneId, styleEntries, particleEntries, null, styleTitle, particleTitle, null, false);

        public void ConfigureRuntime(
            string defaultStyle, string defaultParticlePreset, string defaultAccessory,
            IEnumerable<CursorStyleEntry> styleEntries, IEnumerable<CursorParticleEntry> particleEntries, IEnumerable<CursorAccessoryEntry> accessoryEntries,
            CursorLocalizedText styleTitle = null, CursorLocalizedText particleTitle = null, CursorLocalizedText accessoryTitle = null, bool requirePixelPerfect = false)
        {
            defaultStyleId = defaultStyle ?? string.Empty;
            defaultParticlePresetId = defaultParticlePreset ?? string.Empty;
            defaultAccessoryId = defaultAccessory ?? string.Empty;
            this.requirePixelPerfect = requirePixelPerfect;
            if (styleTitle != null) styleSettingTitle = styleTitle;
            if (particleTitle != null) particleSettingTitle = particleTitle;
            if (accessoryTitle != null) accessorySettingTitle = accessoryTitle;
            styles = styleEntries != null ? new List<CursorStyleEntry>(styleEntries) : new List<CursorStyleEntry>();
            particlePresets = particleEntries != null ? new List<CursorParticleEntry>(particleEntries) : new List<CursorParticleEntry>();
            accessories = accessoryEntries != null ? new List<CursorAccessoryEntry>(accessoryEntries) : new List<CursorAccessoryEntry>();
            _validationCached = false;
        }

        public bool TryGetStyle(string styleId, out CursorStyleEntry entry) => TryFindById(styles, styleId, s => s.Id, out entry);
        public bool TryGetSystemDefaultStyle(out CursorStyleEntry entry) => TryFindFirst(styles, s => s.UseSystemCursor, out entry);
        public bool TryResolveStyle(string styleId, out CursorStyleEntry entry)
        {
            if (!ValidateConfiguration(out _)) { entry = null; return false; }
            return TryGetStyle(styleId, out entry) || TryGetStyle(defaultStyleId, out entry);
        }

        public bool TryGetParticlePreset(string presetId, out CursorParticleEntry entry) => TryFindById(particlePresets, presetId, p => p.Id, out entry);
        public bool TryGetDisabledParticlePreset(out CursorParticleEntry entry) => TryFindFirst(particlePresets, p => p.IsDisabledPreset, out entry);
        public bool TryGetAccessory(string accessoryId, out CursorAccessoryEntry entry) => TryFindById(accessories, accessoryId, a => a.Id, out entry);
        public bool TryGetDisabledAccessory(out CursorAccessoryEntry entry) => TryFindFirst(accessories, a => a.IsDisabledAccessory, out entry);

        public bool ValidateConfiguration(out string reason)
        {
            if (_validationCached)
            {
                reason = _cachedValidationError;
                return _cachedValidationOk;
            }

            List<string> errors = ValidateDetailed();
            _cachedValidationOk = errors.Count == 0;
            _cachedValidationError = _cachedValidationOk ? string.Empty : errors[0];
            _validationCached = true;
            reason = _cachedValidationError;
            return _cachedValidationOk;
        }

        public List<string> ValidateDetailed()
        {
            var errors = new List<string>();
            if (styles == null || styles.Count == 0) { errors.Add("style list is empty"); return errors; }

            ValidateStyles(errors);
            ValidateParticles(errors);
            ValidateAccessories(errors);
            ValidateTitle(styleSettingTitle, "style setting title", errors);
            ValidateTitle(particleSettingTitle, "particle setting title", errors);
            return errors;
        }

        private void ValidateStyles(List<string> errors)
        {
            var styleIds = new HashSet<string>(StringComparer.Ordinal);
            int systemCursorCount = 0;
            for (int i = 0; i < styles.Count; i++)
            {
                CursorStyleEntry entry = styles[i];
                if (entry == null) { errors.Add($"style list contains a null entry at index {i}"); continue; }
                ValidateIdAndName("style", entry.Id, entry.DisplayName, styleIds, errors);
                if (entry.UseSystemCursor) systemCursorCount++;
                else ValidateStyleEntryFields(entry, errors);
                ValidateStateOverrides(entry, errors);
            }

            if (!styleIds.Contains(defaultStyleId ?? string.Empty)) errors.Add($"default style ID does not exist: '{defaultStyleId}'");
            if (systemCursorCount != 1) errors.Add($"expected exactly one system cursor entry, found {systemCursorCount}");
        }

        private static void ValidateStyleEntryFields(CursorStyleEntry entry, List<string> errors)
        {
            if (!entry.HasValidBaseFrameSource) errors.Add($"style '{entry.Id}' has no valid direct frame or asset key");
            if (!IsFiniteNonNegativeHotspot(entry.Hotspot)) errors.Add($"style '{entry.Id}' hotspot is not finite or is negative");
            if (!IsFiniteNonNegative(entry.FrameInterval)) errors.Add($"style '{entry.Id}' frameInterval is not finite");
            if (!IsFiniteNonNegative(entry.IdleDelaySeconds)) errors.Add($"style '{entry.Id}' idleDelaySeconds is not finite");
            if (!IsFiniteNonNegative(entry.IdleFrameInterval)) errors.Add($"style '{entry.Id}' idleFrameInterval is not finite");
        }

        private static void ValidateStateOverrides(CursorStyleEntry entry, List<string> errors)
        {
            IReadOnlyList<CursorStateFrameOverride> overrides = entry.StateOverrides;
            if (overrides.Count == 0) return;
            var seenStates = new HashSet<CursorSemanticState>();
            for (int s = 0; s < overrides.Count; s++)
            {
                CursorStateFrameOverride so = overrides[s];
                if (so == null) { errors.Add($"style '{entry.Id}' contains a null state override"); continue; }
                if (!seenStates.Add(so.State)) errors.Add($"style '{entry.Id}' duplicates state override '{so.State}'");
                if (!so.HasValidBaseFrameSource) errors.Add($"style '{entry.Id}' state override '{so.State}' has no valid frame source");
                if (!IsFiniteNonNegativeHotspot(so.Hotspot)) errors.Add($"style '{entry.Id}' state override '{so.State}' hotspot is invalid");
            }
        }

        private void ValidateParticles(List<string> errors)
        {
            if (particlePresets == null || particlePresets.Count == 0) return;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int disabledCount = 0, followCount = 0;
            for (int i = 0; i < particlePresets.Count; i++)
                ValidateParticleEntry(particlePresets[i], i, ids, ref disabledCount, ref followCount, errors);

            ValidateOptionListFooter("particle preset", defaultParticlePresetId, ids, disabledCount, followCount, errors);
            ValidateStyleDefaultRefs("defaultParticlePresetId", "preset", s => s.DefaultParticlePresetId, ids,
                id => TryGetParticlePreset(id, out var t) && t.FollowActiveCursorStyle, errors);
        }

        private static void ValidateParticleEntry(CursorParticleEntry p, int index, HashSet<string> ids, ref int disabledCount, ref int followCount, List<string> errors)
        {
            if (p == null) { errors.Add($"particle preset list contains a null entry at index {index}"); return; }
            ValidateIdAndName("particle preset", p.Id, p.DisplayName, ids, errors);
            if (p.IsDisabledPreset && p.FollowActiveCursorStyle) errors.Add($"particle preset '{p.Id}' cannot be both disabled and follow-cursor");
            if (p.IsDisabledPreset) disabledCount++;
            else if (p.FollowActiveCursorStyle) followCount++;
            else if (p.Profile == null) errors.Add($"particle preset '{p.Id}' profile is missing");
            else if (!p.Profile.Validate(out string r)) errors.Add($"particle preset '{p.Id}' profile is invalid: {r}");
        }

        private void ValidateAccessories(List<string> errors)
        {
            if (accessories == null || accessories.Count == 0) return;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int disabledCount = 0, followCount = 0;
            for (int i = 0; i < accessories.Count; i++)
                ValidateAccessoryEntry(accessories[i], i, ids, ref disabledCount, ref followCount, errors);

            ValidateOptionListFooter("accessory", defaultAccessoryId, ids, disabledCount, followCount, errors);
            ValidateStyleDefaultRefs("defaultAccessoryId", "accessory", s => s.DefaultAccessoryId, ids,
                id => TryGetAccessory(id, out var t) && t.FollowActiveCursorStyle, errors);
            ValidateTitle(accessorySettingTitle, "accessory setting title", errors);
        }

        private static void ValidateAccessoryEntry(CursorAccessoryEntry a, int index, HashSet<string> ids, ref int disabledCount, ref int followCount, List<string> errors)
        {
            if (a == null) { errors.Add($"accessory list contains a null entry at index {index}"); return; }
            ValidateIdAndName("accessory", a.Id, a.DisplayName, ids, errors);
            if (a.IsDisabledAccessory && a.FollowActiveCursorStyle) errors.Add($"accessory '{a.Id}' cannot be both disabled and follow-cursor");
            if (a.IsDisabledAccessory) disabledCount++;
            else if (a.FollowActiveCursorStyle) followCount++;
            else
            {
                if (!a.HasValidBaseFrameSource) errors.Add($"accessory '{a.Id}' has no valid direct sprite or asset key");
                if (a.Profile == null) errors.Add($"accessory '{a.Id}' profile is missing");
                else if (!a.Profile.Validate(out string r)) errors.Add($"accessory '{a.Id}' profile is invalid: {r}");
            }
        }

        private static void ValidateOptionListFooter(string label, string defaultId, HashSet<string> ids, int disabledCount, int followCount, List<string> errors)
        {
            string entryNoun = label == "accessory" ? "accessory entry" : label;
            if (disabledCount > 1) errors.Add($"expected at most one disabled {entryNoun}, found {disabledCount}");
            if (followCount > 1) errors.Add($"expected at most one follow-cursor {entryNoun}, found {followCount}");
            if (!string.IsNullOrWhiteSpace(defaultId) && !ids.Contains(defaultId))
                errors.Add($"default {label} ID does not exist: '{defaultId}'");
        }

        private void ValidateStyleDefaultRefs(string fieldName, string targetNoun, Func<CursorStyleEntry, string> selector, HashSet<string> ids, Func<string, bool> isFollowCursor, List<string> errors)
        {
            for (int i = 0; i < styles.Count; i++)
            {
                CursorStyleEntry st = styles[i];
                string refId = st != null ? selector(st) : null;
                if (string.IsNullOrWhiteSpace(refId)) continue;
                if (!ids.Contains(refId)) errors.Add($"style '{st.Id}' references unknown {fieldName} '{refId}'");
                else if (isFollowCursor(refId)) errors.Add($"style '{st.Id}' {fieldName} cannot point to a follow-cursor {targetNoun}");
            }
        }

        private static void ValidateIdAndName(string label, string id, CursorLocalizedText name, HashSet<string> ids, List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) errors.Add($"{label} ID is empty or duplicated: '{id}'");
            if (name == null) errors.Add($"{label} '{id}' display name is missing");
            else if (!name.Validate(out string r)) errors.Add($"{label} '{id}' display name is invalid: {r}");
        }

        private static void ValidateTitle(CursorLocalizedText title, string label, List<string> errors)
        {
            if (title == null) errors.Add($"{label} is missing");
            else if (!title.Validate(out string r)) errors.Add($"{label} is invalid: {r}");
        }

        private static bool TryFindById<T>(List<T> list, string id, Func<T, string> getId, out T entry) where T : class
        {
            if (!string.IsNullOrWhiteSpace(id) && list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    T item = list[i];
                    if (item != null && string.Equals(getId(item), id, StringComparison.Ordinal)) { entry = item; return true; }
                }
            }
            entry = null;
            return false;
        }

        private static bool TryFindFirst<T>(List<T> list, Func<T, bool> predicate, out T entry) where T : class
        {
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    T item = list[i];
                    if (item != null && predicate(item)) { entry = item; return true; }
                }
            }
            entry = null;
            return false;
        }

        public static bool IsFiniteNonNegativeHotspot(Vector2 hotspot) => IsFiniteNonNegative(hotspot.x) && IsFiniteNonNegative(hotspot.y);

        public static bool IsHotspotWithinFrame(Vector2 hotspot, Texture2D frame) =>
            frame != null && IsFiniteNonNegativeHotspot(hotspot) && hotspot.x < frame.width && hotspot.y < frame.height;

        public static bool HasValidAnimation(IReadOnlyList<Texture2D> animationFrames, float frameInterval)
        {
            if (animationFrames == null || animationFrames.Count < 2 || !IsFinite(frameInterval) || frameInterval < MinimumAnimationFrameIntervalSeconds)
                return false;
            Texture2D first = animationFrames[0];
            if (first == null) return false;
            for (int i = 1; i < animationFrames.Count; i++)
            {
                Texture2D f = animationFrames[i];
                if (f == null || f.width != first.width || f.height != first.height) return false;
            }
            return true;
        }

        internal static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        private static bool IsFiniteNonNegative(float v) => IsFinite(v) && v >= 0f;
    }

    [Serializable]
    public sealed class CursorStyleEntry
    {
        [SerializeField] private string id = string.Empty;
        [SerializeField] private string category = string.Empty;
        [SerializeField] private CursorLocalizedText displayName = new CursorLocalizedText();
        [SerializeField] private bool useSystemCursor;
        [SerializeField] private string defaultParticlePresetId = string.Empty;
        [SerializeField] private string defaultAccessoryId = string.Empty;
        [SerializeField] private string[] frameAssetKeys = Array.Empty<string>();
        [SerializeField] private Texture2D[] directFrames = Array.Empty<Texture2D>();
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float frameInterval = 0.12f;
        [SerializeField] private string[] idleFrameAssetKeys = Array.Empty<string>();
        [SerializeField] private Texture2D[] directIdleFrames = Array.Empty<Texture2D>();
        [SerializeField, Min(0.2f)] private float idleDelaySeconds = 2.5f;
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float idleFrameInterval = 0.24f;
        [SerializeField] private Vector2 hotspot;
        [SerializeField] private string previewAssetKey = string.Empty;
        [SerializeField] private List<CursorStateFrameOverride> stateOverrides = new List<CursorStateFrameOverride>();
        [SerializeField] private CursorUnlockRule unlockRule = new CursorUnlockRule();

        public CursorStyleEntry() { }

        public CursorStyleEntry(
            string id, CursorLocalizedText displayName, bool useSystemCursor = false,
            string[] frameAssetKeys = null, Texture2D[] directFrames = null, float frameInterval = 0.12f,
            Vector2 hotspot = default, string defaultParticlePresetId = "", string category = "",
            CursorUnlockRule unlockRule = null, List<CursorStateFrameOverride> stateOverrides = null,
            string previewAssetKey = "", string defaultAccessoryId = "",
            string[] idleFrameAssetKeys = null, Texture2D[] directIdleFrames = null,
            float idleDelaySeconds = 2.5f, float idleFrameInterval = 0.24f)
        {
            this.id = id ?? string.Empty;
            this.displayName = displayName ?? new CursorLocalizedText(id ?? string.Empty);
            this.useSystemCursor = useSystemCursor;
            this.frameAssetKeys = frameAssetKeys ?? Array.Empty<string>();
            this.directFrames = directFrames ?? Array.Empty<Texture2D>();
            this.frameInterval = frameInterval;
            this.hotspot = hotspot;
            this.defaultParticlePresetId = defaultParticlePresetId ?? string.Empty;
            this.defaultAccessoryId = defaultAccessoryId ?? string.Empty;
            this.idleFrameAssetKeys = idleFrameAssetKeys ?? Array.Empty<string>();
            this.directIdleFrames = directIdleFrames ?? Array.Empty<Texture2D>();
            this.idleDelaySeconds = idleDelaySeconds;
            this.idleFrameInterval = idleFrameInterval;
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
        public string DefaultAccessoryId => defaultAccessoryId ?? string.Empty;
        public IReadOnlyList<string> FrameAssetKeys => frameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Texture2D> DirectFrames => directFrames ?? Array.Empty<Texture2D>();
        public float FrameInterval => frameInterval;
        public IReadOnlyList<string> IdleFrameAssetKeys => idleFrameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Texture2D> DirectIdleFrames => directIdleFrames ?? Array.Empty<Texture2D>();
        public float IdleDelaySeconds => idleDelaySeconds;
        public float IdleFrameInterval => idleFrameInterval;
        public Vector2 Hotspot => hotspot;
        public string PreviewAssetKey => !string.IsNullOrWhiteSpace(previewAssetKey) ? previewAssetKey : (frameAssetKeys != null && frameAssetKeys.Length > 0 ? frameAssetKeys[0] ?? string.Empty : string.Empty);
        public IReadOnlyList<CursorStateFrameOverride> StateOverrides => stateOverrides ?? (IReadOnlyList<CursorStateFrameOverride>)Array.Empty<CursorStateFrameOverride>();
        public CursorUnlockRule UnlockRule => unlockRule;
        public bool HasDirectBaseFrame => directFrames != null && directFrames.Length > 0 && directFrames[0] != null;
        public bool HasAssetKeyBaseFrame => frameAssetKeys != null && frameAssetKeys.Length > 0 && !string.IsNullOrWhiteSpace(frameAssetKeys[0]);
        public bool HasValidBaseFrameSource => HasDirectBaseFrame || HasAssetKeyBaseFrame;
        public bool HasDirectIdleFrame => directIdleFrames != null && directIdleFrames.Length > 0 && directIdleFrames[0] != null;
        public bool HasAssetKeyIdleFrame => idleFrameAssetKeys != null && idleFrameAssetKeys.Length > 0 && !string.IsNullOrWhiteSpace(idleFrameAssetKeys[0]);
        public bool HasValidIdleFrameSource => HasDirectIdleFrame || HasAssetKeyIdleFrame;
        public string GetDisplayName(string languageCode) => displayName?.Resolve(languageCode, Id) ?? Id;

        public bool TryGetStateOverride(CursorSemanticState state, out CursorStateFrameOverride result)
        {
            if (state != CursorSemanticState.Default && stateOverrides != null)
            {
                for (int i = 0; i < stateOverrides.Count; i++)
                {
                    CursorStateFrameOverride c = stateOverrides[i];
                    if (c != null && c.State == state) { result = c; return true; }
                }
            }
            result = null;
            return false;
        }
    }

    [Serializable]
    public sealed class CursorStateFrameOverride
    {
        [SerializeField] private CursorSemanticState state = CursorSemanticState.Aim;
        [SerializeField] private string[] frameAssetKeys = Array.Empty<string>();
        [SerializeField] private Texture2D[] directFrames = Array.Empty<Texture2D>();
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float frameInterval = 0.12f;
        [SerializeField] private Vector2 hotspot;

        public CursorStateFrameOverride() { }

        public CursorStateFrameOverride(CursorSemanticState state, string[] frameAssetKeys = null, Texture2D[] directFrames = null, float frameInterval = 0.12f, Vector2 hotspot = default)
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
        public bool HasAssetKeyBaseFrame => frameAssetKeys != null && frameAssetKeys.Length > 0 && !string.IsNullOrWhiteSpace(frameAssetKeys[0]);
        public bool HasValidBaseFrameSource => HasDirectBaseFrame || HasAssetKeyBaseFrame;
    }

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

        public CursorParticleEntry() { }

        public CursorParticleEntry(
            string id, CursorLocalizedText displayName, bool isDisabledPreset = false, bool followActiveCursorStyle = false,
            CursorParticleProfile profile = null, string spriteAssetKey = "", Sprite directSprite = null, string category = "", CursorUnlockRule unlockRule = null)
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
        public string GetDisplayName(string languageCode) => displayName?.Resolve(languageCode, Id) ?? Id;
    }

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
            if (!CursorCatalogAsset.IsFinite(spawnInterval) || spawnInterval <= 0f) { reason = "spawnInterval must be positive"; return false; }
            if (!CursorCatalogAsset.IsFinite(lifetime) || lifetime <= 0f) { reason = "lifetime must be positive"; return false; }
            if (float.IsNaN(minSize) || float.IsNaN(maxSize) || minSize <= 0f || maxSize < minSize) { reason = "size range is invalid"; return false; }
            if (float.IsNaN(heightMultiplier) || heightMultiplier <= 0f) { reason = "heightMultiplier must be positive"; return false; }
            if (clickBurstCount < 0 || clickBurstSpeed < 0f || speedEmissionBoost < 0f || idleSpawnMultiplier < 0f)
            { reason = "burst or emission modulation values cannot be negative"; return false; }
            reason = string.Empty;
            return true;
        }
    }

    [Serializable]
    public sealed class CursorAccessoryEntry
    {
        [SerializeField] private string id = string.Empty;
        [SerializeField] private string category = string.Empty;
        [SerializeField] private CursorLocalizedText displayName = new CursorLocalizedText();
        [SerializeField] private bool isDisabledAccessory;
        [SerializeField] private bool followActiveCursorStyle;
        [SerializeField] private string[] frameAssetKeys = Array.Empty<string>();
        [SerializeField] private Sprite[] directFrames = Array.Empty<Sprite>();
        [SerializeField] private string[] idleFrameAssetKeys = Array.Empty<string>();
        [SerializeField] private Sprite[] directIdleFrames = Array.Empty<Sprite>();
        [SerializeField] private string[] clickFrameAssetKeys = Array.Empty<string>();
        [SerializeField] private Sprite[] directClickFrames = Array.Empty<Sprite>();
        [SerializeField] private string previewAssetKey = string.Empty;
        [SerializeField] private CursorAccessoryProfile profile = new CursorAccessoryProfile();
        [SerializeField] private CursorUnlockRule unlockRule = new CursorUnlockRule();

        public CursorAccessoryEntry() { }

        public CursorAccessoryEntry(
            string id, CursorLocalizedText displayName, bool isDisabledAccessory = false, bool followActiveCursorStyle = false,
            string[] frameAssetKeys = null, Sprite[] directFrames = null, string[] idleFrameAssetKeys = null, Sprite[] directIdleFrames = null,
            string[] clickFrameAssetKeys = null, Sprite[] directClickFrames = null, CursorAccessoryProfile profile = null,
            string category = "", CursorUnlockRule unlockRule = null, string previewAssetKey = "")
        {
            this.id = id ?? string.Empty;
            this.displayName = displayName ?? new CursorLocalizedText(id ?? string.Empty);
            this.isDisabledAccessory = isDisabledAccessory;
            this.followActiveCursorStyle = followActiveCursorStyle;
            this.frameAssetKeys = frameAssetKeys ?? Array.Empty<string>();
            this.directFrames = directFrames ?? Array.Empty<Sprite>();
            this.idleFrameAssetKeys = idleFrameAssetKeys ?? Array.Empty<string>();
            this.directIdleFrames = directIdleFrames ?? Array.Empty<Sprite>();
            this.clickFrameAssetKeys = clickFrameAssetKeys ?? Array.Empty<string>();
            this.directClickFrames = directClickFrames ?? Array.Empty<Sprite>();
            this.profile = profile ?? new CursorAccessoryProfile();
            this.category = category ?? string.Empty;
            this.unlockRule = unlockRule ?? new CursorUnlockRule();
            this.previewAssetKey = previewAssetKey ?? string.Empty;
        }

        public string Id => id ?? string.Empty;
        public string Category => category ?? string.Empty;
        public CursorLocalizedText DisplayName => displayName;
        public bool IsDisabledAccessory => isDisabledAccessory;
        public bool FollowActiveCursorStyle => followActiveCursorStyle;
        public IReadOnlyList<string> FrameAssetKeys => frameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Sprite> DirectFrames => directFrames ?? Array.Empty<Sprite>();
        public IReadOnlyList<string> IdleFrameAssetKeys => idleFrameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Sprite> DirectIdleFrames => directIdleFrames ?? Array.Empty<Sprite>();
        public IReadOnlyList<string> ClickFrameAssetKeys => clickFrameAssetKeys ?? Array.Empty<string>();
        public IReadOnlyList<Sprite> DirectClickFrames => directClickFrames ?? Array.Empty<Sprite>();
        public CursorAccessoryProfile Profile => profile;
        public CursorUnlockRule UnlockRule => unlockRule;
        public string PreviewAssetKey => !string.IsNullOrWhiteSpace(previewAssetKey) ? previewAssetKey : (frameAssetKeys != null && frameAssetKeys.Length > 0 ? frameAssetKeys[0] ?? string.Empty : string.Empty);
        public bool HasDirectBaseFrame => directFrames != null && directFrames.Length > 0 && directFrames[0] != null;
        public bool HasAssetKeyBaseFrame => frameAssetKeys != null && frameAssetKeys.Length > 0 && !string.IsNullOrWhiteSpace(frameAssetKeys[0]);
        public bool HasValidBaseFrameSource => HasDirectBaseFrame || HasAssetKeyBaseFrame;
        public string GetDisplayName(string languageCode) => displayName?.Resolve(languageCode, Id) ?? Id;
    }

    [Serializable]
    public sealed class CursorAccessoryProfile
    {
        [SerializeField] private bool enabled = true;
        [SerializeField] private Vector2 anchorOffset = new Vector2(20f, -20f);
        [SerializeField, Range(1, 6)] private int pixelScale = 2;
        [SerializeField] private bool pixelSnapPosition = true;
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float frameInterval = 0.16f;
        [SerializeField, Min(0.2f)] private float idleDelaySeconds = 1.8f;
        [SerializeField, Min(CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds)] private float idleFrameInterval = 0.28f;
        [SerializeField, Min(0f)] private float idleBobAmplitude = 2f;
        [SerializeField, Min(0f)] private float idleBobFrequency = 1.5f;
        [SerializeField, Min(0f)] private float followSmoothTime = 0.04f;
        [SerializeField, Min(0f)] private float maxLagPixels = 14f;
        [SerializeField, Range(0f, 30f)] private float swayDegrees = 0f;
        [SerializeField, Min(0f)] private float clickBouncePixels = 4f;
        [SerializeField, Min(0.05f)] private float clickDurationSeconds = 0.16f;
        [SerializeField, Min(0f)] private float clickCooldownSeconds = 0.25f;
        [SerializeField] private Color tint = Color.white;

        [Header("Pixel-Perfect Verlet Tether")]
        [SerializeField] private bool tetherEnabled;
        [SerializeField] private Vector2 tetherStartOffset = new Vector2(16f, -16f);
        [SerializeField] private Vector2 tetherHandOffset = new Vector2(-22f, 4f);
        [SerializeField, Range(2, 10)] private int tetherSegments = 5;
        [SerializeField, Min(1f)] private float tetherSegmentLength = 2.7f;
        [SerializeField, Min(0f)] private float tetherGravity = 165f;
        [SerializeField, Range(0.1f, 0.99f)] private float tetherDamping = 0.76f;
        [SerializeField, Min(0f)] private float tetherRestPull = 19f;
        [SerializeField] private Color tetherCoreColor = new Color(0.95f, 0.21f, 0.32f, 1f);
        [SerializeField] private Color tetherHighlightColor = new Color(1f, 0.78f, 0.82f, 1f);
        [SerializeField] private Color tetherOutlineColor = new Color(0.08f, 0.07f, 0.13f, 1f);

        public bool Enabled { get => enabled; set => enabled = value; }
        public Vector2 AnchorOffset { get => anchorOffset; set => anchorOffset = value; }
        public int PixelScale { get => pixelScale; set => pixelScale = value; }
        public bool PixelSnapPosition { get => pixelSnapPosition; set => pixelSnapPosition = value; }
        public float FrameInterval { get => frameInterval; set => frameInterval = value; }
        public float IdleDelaySeconds { get => idleDelaySeconds; set => idleDelaySeconds = value; }
        public float IdleFrameInterval { get => idleFrameInterval; set => idleFrameInterval = value; }
        public float IdleBobAmplitude { get => idleBobAmplitude; set => idleBobAmplitude = value; }
        public float IdleBobFrequency { get => idleBobFrequency; set => idleBobFrequency = value; }
        public float FollowSmoothTime { get => followSmoothTime; set => followSmoothTime = value; }
        public float MaxLagPixels { get => maxLagPixels; set => maxLagPixels = value; }
        public float SwayDegrees { get => swayDegrees; set => swayDegrees = value; }
        public float ClickBouncePixels { get => clickBouncePixels; set => clickBouncePixels = value; }
        public float ClickDurationSeconds { get => clickDurationSeconds; set => clickDurationSeconds = value; }
        public float ClickCooldownSeconds { get => clickCooldownSeconds; set => clickCooldownSeconds = value; }
        public Color Tint { get => tint; set => tint = value; }
        public bool TetherEnabled { get => tetherEnabled; set => tetherEnabled = value; }
        public Vector2 TetherStartOffset { get => tetherStartOffset; set => tetherStartOffset = value; }
        public Vector2 TetherHandOffset { get => tetherHandOffset; set => tetherHandOffset = value; }
        public int TetherSegments { get => tetherSegments; set => tetherSegments = value; }
        public float TetherSegmentLength { get => tetherSegmentLength; set => tetherSegmentLength = value; }
        public float TetherGravity { get => tetherGravity; set => tetherGravity = value; }
        public float TetherDamping { get => tetherDamping; set => tetherDamping = value; }
        public float TetherRestPull { get => tetherRestPull; set => tetherRestPull = value; }
        public Color TetherCoreColor { get => tetherCoreColor; set => tetherCoreColor = value; }
        public Color TetherHighlightColor { get => tetherHighlightColor; set => tetherHighlightColor = value; }
        public Color TetherOutlineColor { get => tetherOutlineColor; set => tetherOutlineColor = value; }

        public bool Validate(out string reason)
        {
            if (pixelScale < 1 || pixelScale > 6) { reason = "pixelScale must be an integer between 1 and 6"; return false; }
            if (!CursorCatalogAsset.IsFinite(anchorOffset.x) || !CursorCatalogAsset.IsFinite(anchorOffset.y)) { reason = "anchorOffset must be finite"; return false; }
            if (float.IsNaN(frameInterval) || frameInterval < CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds) { reason = "frameInterval is invalid"; return false; }
            if (float.IsNaN(idleFrameInterval) || idleFrameInterval < CursorCatalogAsset.MinimumAnimationFrameIntervalSeconds) { reason = "idleFrameInterval is invalid"; return false; }
            if (float.IsNaN(idleDelaySeconds) || idleDelaySeconds < 0.1f) { reason = "idleDelaySeconds must be at least 0.1"; return false; }
            if (idleBobAmplitude < 0f || idleBobFrequency < 0f || followSmoothTime < 0f || maxLagPixels < 0f || swayDegrees < 0f || clickBouncePixels < 0f || clickDurationSeconds <= 0f || clickCooldownSeconds < 0f)
            { reason = "motion parameters cannot be negative"; return false; }
            if (tetherEnabled && !ValidateTether(out reason)) return false;
            reason = string.Empty;
            return true;
        }

        private bool ValidateTether(out string reason)
        {
            if (tetherSegments < 2 || tetherSegments > 10) { reason = "tetherSegments must be between 2 and 10"; return false; }
            if (!CursorCatalogAsset.IsFinite(tetherSegmentLength) || tetherSegmentLength < 1f) { reason = "tetherSegmentLength must be at least 1"; return false; }
            if (float.IsNaN(tetherGravity) || tetherGravity < 0f || float.IsNaN(tetherDamping) || tetherDamping <= 0f || tetherDamping >= 1f || float.IsNaN(tetherRestPull) || tetherRestPull < 0f)
            { reason = "tether physics parameters are out of range"; return false; }
            reason = string.Empty;
            return true;
        }
    }
}
