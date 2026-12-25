using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Festival;
using ZeroEngine.Festival.Unity;
using ZeroEngine.HubDecoration.Unity;

namespace ZeroEngine.HubDecoration.Festival
{
    /// <summary>
    /// Optional extension attachable to a <see cref="FestivalDefinitionAsset"/> so any ZeroEngine game
    /// can declare seasonal slot/track/zone decorations (backed by EITHER a personal catalog <c>decorationId</c>
    /// OR a festival-exclusive <c>directPrefab</c>), festival exclusion volumes, and legacy scene-dressing layer
    /// handoff IDs (<c>sourceLegacyLayerId</c>) so seasonal props have a single spatial owner with zero double-spawning.
    /// </summary>
    [CreateAssetMenu(fileName = "FestivalHubDecorationLayer", menuName = "ZeroEngine/Hub Decoration/Festival Layer Extension")]
    public sealed class FestivalHubLayerExtension : ScriptableObject
    {
        [Serializable]
        public struct FestivalDecorationRule
        {
            [Tooltip("Required stable, unique identifier used for deterministic diffs and Host->Guest snapshot resolution.")]
            public string entryId;
            public string requiredRoomTag;
            public HubPlacementKind kind;
            public string targetId;
            [Tooltip("Catalog decorationId (mutually exclusive with directPrefab).")]
            public string decorationId;
            [Tooltip("Festival-exclusive prefab (mutually exclusive with decorationId; resolved via festival:<festivalId>:<entryId>).")]
            public GameObject directPrefab;
            public string variantId;
            public Vector3 localPosition;
            public Vector3 localEulerAngles;
            public Vector3 localScale;
            public bool flipX;
            public bool overrideSlotPolicy;
            public HubSlotFestivalPolicy explicitPolicy;
            [Tooltip("Optional legacy theme scene-dressing layer ID superseded by this rule (automatically suppressed in legacy theme sessions).")]
            public string sourceLegacyLayerId;
        }

        [Serializable]
        public struct FestivalExclusionRule
        {
            public string volumeId;
            public string requiredRoomTag;
            public Vector3 localMin;
            public Vector3 localMax;
        }

        [SerializeField] private string themeId = string.Empty;
        [SerializeField] private FestivalDecorationRule[] decorationRules = Array.Empty<FestivalDecorationRule>();
        [SerializeField] private FestivalExclusionRule[] exclusionRules = Array.Empty<FestivalExclusionRule>();

        public string ThemeId => (themeId ?? string.Empty).Trim();
        public FestivalDecorationRule[] DecorationRules => decorationRules;
        public FestivalExclusionRule[] ExclusionRules => exclusionRules;

        public HubFestivalLayerInput BuildLayerInput(string festivalId, bool isPeakDay, IHubRoomBinding roomBinding) =>
            BuildLayerInputForTags(festivalId, isPeakDay, roomBinding?.RoomTags);

        public HubFestivalLayerInput BuildLayerInput(string festivalId, bool isPeakDay, HubRoomDescriptor roomDescriptor) =>
            BuildLayerInputForTags(festivalId, isPeakDay, roomDescriptor?.RoomTags);

        private HubFestivalLayerInput BuildLayerInputForTags(string festivalId, bool isPeakDay, IReadOnlyList<string> roomTags)
        {
            var entries = new List<HubFestivalDecorationEntry>();
            var suppressedLegacy = new List<string>();
            var seenEntryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (decorationRules != null)
            {
                for (int i = 0; i < decorationRules.Length; i++)
                {
                    var rule = decorationRules[i];
                    if (!MatchesRoomTags(roomTags, rule.requiredRoomTag)) continue;

                    // Network-visible rules require an explicit stable entryId (never array-index fabricated IDs).
                    if (string.IsNullOrWhiteSpace(rule.entryId))
                    {
                        Debug.LogWarning($"[FestivalHubLayerExtension] Skipping rule #{i} on '{name}' because entryId is empty.");
                        continue;
                    }

                    // Festival entries have no parent placement; reject AttachedSurface and empty TargetId before claiming legacy layers.
                    if (rule.kind != HubPlacementKind.Slot && rule.kind != HubPlacementKind.Track && rule.kind != HubPlacementKind.Zone)
                    {
                        Debug.LogWarning($"[FestivalHubLayerExtension] Skipping rule '{rule.entryId}' on '{name}' because kind '{rule.kind}' is not valid for festival entries.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(rule.targetId))
                    {
                        Debug.LogWarning($"[FestivalHubLayerExtension] Skipping rule '{rule.entryId}' on '{name}' because targetId is empty.");
                        continue;
                    }

                    string id = rule.entryId.Trim();
                    if (!seenEntryIds.Add(id))
                    {
                        Debug.LogWarning($"[FestivalHubLayerExtension] Duplicate entryId '{id}' on '{name}' skipped.");
                        continue;
                    }

                    bool hasCatalogId = !string.IsNullOrWhiteSpace(rule.decorationId);
                    bool hasDirectPrefab = rule.directPrefab != null;
                    if (hasCatalogId == hasDirectPrefab)
                    {
                        Debug.LogWarning($"[FestivalHubLayerExtension] Rule '{id}' on '{name}' must specify EITHER decorationId OR directPrefab (not both/neither).");
                        continue;
                    }

                    HubAssetRef assetRef = hasDirectPrefab
                        ? HubAssetRef.FestivalPrefab(festivalId, id)
                        : HubAssetRef.Catalog(rule.decorationId);

                    Vector3 scale = rule.localScale.sqrMagnitude > 1e-5f ? rule.localScale : Vector3.one;
                    var pose = new HubLocalPose(rule.localPosition.ToHub(), rule.localEulerAngles.ToHub(), scale.ToHub(), rule.flipX);
                    if (!pose.IsFinite)
                    {
                        Debug.LogWarning($"[FestivalHubLayerExtension] Skipping rule '{id}' on '{name}' because pose is non-finite.");
                        continue;
                    }

                    entries.Add(new HubFestivalDecorationEntry(
                        id,
                        rule.kind,
                        rule.targetId,
                        assetRef,
                        pose,
                        rule.variantId,
                        rule.overrideSlotPolicy ? rule.explicitPolicy : (HubSlotFestivalPolicy?)null,
                        rule.sourceLegacyLayerId));

                    if (!string.IsNullOrWhiteSpace(rule.sourceLegacyLayerId))
                        suppressedLegacy.Add(rule.sourceLegacyLayerId.Trim());
                }
            }

            var exclusions = new List<HubFestivalExclusionVolume>();
            if (exclusionRules != null)
            {
                for (int i = 0; i < exclusionRules.Length; i++)
                {
                    var ex = exclusionRules[i];
                    if (!MatchesRoomTags(roomTags, ex.requiredRoomTag)) continue;
                    exclusions.Add(new HubFestivalExclusionVolume(
                        ex.volumeId,
                        new HubBounds3(ex.localMin.ToHub(), ex.localMax.ToHub())));
                }
            }

            return new HubFestivalLayerInput(festivalId, isPeakDay, ThemeId, entries, exclusions, suppressedLegacy);
        }

        public bool TryResolveDirectPrefab(string entryId, out GameObject prefab)
        {
            prefab = null;
            if (string.IsNullOrWhiteSpace(entryId) || decorationRules == null)
                return false;

            string trimmed = entryId.Trim();
            for (int i = 0; i < decorationRules.Length; i++)
            {
                var rule = decorationRules[i];
                if (rule.directPrefab != null &&
                    !string.IsNullOrWhiteSpace(rule.entryId) &&
                    string.Equals(rule.entryId.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    prefab = rule.directPrefab;
                    return true;
                }
            }
            return false;
        }

        public void ConfigureForScript(
            string theme,
            FestivalDecorationRule[] rules = null,
            FestivalExclusionRule[] exclusions = null)
        {
            themeId = theme ?? string.Empty;
            decorationRules = rules ?? Array.Empty<FestivalDecorationRule>();
            exclusionRules = exclusions ?? Array.Empty<FestivalExclusionRule>();
        }

        private static bool MatchesRoomTags(IReadOnlyList<string> roomTags, string requiredTag)
        {
            if (string.IsNullOrWhiteSpace(requiredTag))
                return true;
            if (roomTags == null)
                return false;

            string trimmed = requiredTag.Trim();
            for (int i = 0; i < roomTags.Count; i++)
            {
                if (string.Equals(roomTags[i], trimmed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Resolves <see cref="HubAssetRefKind.FestivalPrefab"/> keys (<c>festival:&lt;festivalId&gt;:&lt;entryId&gt;</c>)
    /// from authored <see cref="FestivalCatalogAsset"/> extensions and optional programmatic runtime entries
    /// so both Host and Guest reconstruct seasonal prefabs deterministically without duplicating them into personal catalogs.
    /// </summary>
    public sealed class FestivalCatalogEntryAssetResolver : IHubFestivalEntryAssetResolver
    {
        private readonly Func<FestivalCatalogAsset> _catalogAccessor;
        private readonly Dictionary<string, HubFestivalResolvedAsset> _runtimePrefabs =
            new Dictionary<string, HubFestivalResolvedAsset>(StringComparer.OrdinalIgnoreCase);

        public FestivalCatalogEntryAssetResolver(Func<FestivalCatalogAsset> catalogAccessor = null)
        {
            _catalogAccessor = catalogAccessor ?? (() => FestivalRuntime.IsInitialized ? FestivalRuntime.Catalog : null);
        }

        public void RegisterRuntimePrefab(
            string festivalId,
            string entryId,
            GameObject prefab,
            Vector3 surfaceLocalOffset = default,
            bool normalizeInstanceRootTransform = false)
        {
            var assetRef = HubAssetRef.FestivalPrefab(festivalId, entryId);
            if (!assetRef.IsValid || prefab == null)
                return;
            _runtimePrefabs[assetRef.AssetId] = new HubFestivalResolvedAsset(prefab, null, surfaceLocalOffset, normalizeInstanceRootTransform);
        }

        public void ClearRuntimePrefabs() => _runtimePrefabs.Clear();

        public bool TryResolveFestivalAsset(string festivalAssetKey, out HubFestivalResolvedAsset resolved)
        {
            resolved = default;
            if (string.IsNullOrWhiteSpace(festivalAssetKey))
                return false;

            string key = festivalAssetKey.Trim();
            if (_runtimePrefabs.TryGetValue(key, out resolved) && resolved.IsValid)
                return true;

            if (!TryParseFestivalAssetKey(key, out string festivalId, out string entryId))
                return false;

            FestivalCatalogAsset catalog = _catalogAccessor?.Invoke();
            if (catalog != null &&
                catalog.TryGetDefinition(festivalId, out FestivalDefinitionAsset def) &&
                def != null &&
                def.TryGetExtension<FestivalHubLayerExtension>(out var ext) &&
                ext != null &&
                ext.TryResolveDirectPrefab(entryId, out GameObject prefab) &&
                prefab != null)
            {
                resolved = new HubFestivalResolvedAsset(prefab);
                return true;
            }

            return false;
        }

        public static bool TryParseFestivalAssetKey(string key, out string festivalId, out string entryId)
        {
            festivalId = string.Empty;
            entryId = string.Empty;
            if (string.IsNullOrWhiteSpace(key))
                return false;

            const string prefix = "festival:";
            if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;

            int secondColon = key.IndexOf(':', prefix.Length);
            if (secondColon <= prefix.Length || secondColon >= key.Length - 1)
                return false;

            festivalId = key.Substring(prefix.Length, secondColon - prefix.Length).Trim();
            entryId = key.Substring(secondColon + 1).Trim();
            return !string.IsNullOrEmpty(festivalId) && !string.IsNullOrEmpty(entryId);
        }
    }

    /// <summary>
    /// Translates <see cref="FestivalSnapshot"/> + <see cref="FestivalCatalogAsset"/> into
    /// <see cref="HubFestivalLayerInput"/> for <see cref="HubLayerComposer"/>.
    /// Automatically respects <see cref="HubAuthorityMode.RemoteReadOnly"/> so visiting guests never
    /// bleed their local festival calendar into a host's base.
    /// </summary>
    public static class FestivalHubLayerBridge
    {
        public static HubFestivalLayerInput BuildFromFestivalId(
            string festivalId,
            bool isPeakDay,
            FestivalCatalogAsset catalog,
            IHubRoomBinding roomBinding)
        {
            if (string.IsNullOrWhiteSpace(festivalId))
                return null;

            string primaryId = festivalId.Trim();
            if (catalog != null &&
                catalog.TryGetDefinition(primaryId, out FestivalDefinitionAsset def) &&
                def != null &&
                def.TryGetExtension<FestivalHubLayerExtension>(out var ext) &&
                ext != null)
            {
                return ext.BuildLayerInput(primaryId, isPeakDay, roomBinding);
            }

            return new HubFestivalLayerInput(primaryId, isPeakDay);
        }

        public static HubFestivalLayerInput BuildFromFestivalId(
            string festivalId,
            bool isPeakDay,
            FestivalCatalogAsset catalog,
            HubRoomDescriptor roomDescriptor)
        {
            if (string.IsNullOrWhiteSpace(festivalId))
                return null;

            string primaryId = festivalId.Trim();
            if (catalog != null &&
                catalog.TryGetDefinition(primaryId, out FestivalDefinitionAsset def) &&
                def != null &&
                def.TryGetExtension<FestivalHubLayerExtension>(out var ext) &&
                ext != null)
            {
                return ext.BuildLayerInput(primaryId, isPeakDay, roomDescriptor);
            }

            return new HubFestivalLayerInput(primaryId, isPeakDay);
        }

        public static HubFestivalLayerInput BuildFromSnapshot(
            FestivalSnapshot snapshot,
            FestivalCatalogAsset catalog,
            IHubRoomBinding roomBinding)
        {
            if (snapshot == null || !snapshot.HasActiveFestival || string.IsNullOrEmpty(snapshot.PrimaryFestivalId))
                return null;

            bool isPeak = snapshot.PrimaryFestival != null && snapshot.PrimaryFestival.IsPeakDay;
            return BuildFromFestivalId(snapshot.PrimaryFestivalId, isPeak, catalog, roomBinding);
        }

        public static HubFestivalLayerInput BuildLocalOrNull(
            HubPresentationAuthorityController authority,
            FestivalCatalogAsset catalog,
            IHubRoomBinding roomBinding)
        {
            if (authority != null && authority.IsReadOnly)
                return null;

            if (!FestivalRuntime.IsInitialized)
                return null;

            return BuildFromSnapshot(FestivalRuntime.Current, catalog ?? FestivalRuntime.Catalog, roomBinding);
        }
    }

#if ZE_HUBDECOR_HAS_FESTIVAL_PRESENTATION_CONTROL
    /// <summary>
    /// Universal zero-glue contributor that coordinates <see cref="FestivalPresentationControl"/> leases
    /// for <see cref="FestivalMountPoint"/>, <see cref="FestivalActiveToggle"/>, and <see cref="FestivalVisualSwap"/>
    /// inside a <see cref="HubDecorationSession"/>'s room hierarchy.
    /// Automatically prevents double-spawning, respects <see cref="HubFestivalOverlayMode"/>, and blocks guest
    /// local calendar bleed during <see cref="HubAuthorityMode.GuestPending"/> and <see cref="HubAuthorityMode.RemoteReadOnly"/>.
    /// Requires <c>com.zerogamestudio.zeroengine.festival &gt;= 0.3.0</c>.
    /// </summary>
    public sealed class FestivalPresentationLeaseContributor : IHubPresentationLifecycleContributor
    {
        private readonly bool _scopeToRoomHierarchy;
        private FestivalPresentationLease _lease;
        private bool _disposed;

        public FestivalPresentationLeaseContributor(bool scopeToRoomHierarchy = true)
        {
            _scopeToRoomHierarchy = scopeToRoomHierarchy;
        }

        public void BeforeMount(in HubPresentationPreMountContext context)
        {
            if (_disposed)
                return;
            ApplyPolicy(context.RoomBinding, context.Composition, context.AuthorityMode);
        }

        public void Apply(in HubPresentationApplyContext context)
        {
            if (_disposed)
                return;
            ApplyPolicy(context.RoomBinding, context.Composition, context.AuthorityMode);
        }

        public void AfterUnmountAll()
        {
            ReleaseLease();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            ReleaseLease();
        }

        private void ApplyPolicy(IHubRoomBinding binding, ResolvedHubComposition composition, HubAuthorityMode authorityMode)
        {
            Transform scopeRoot = _scopeToRoomHierarchy && binding != null ? binding.RootTransform : null;
            IReadOnlyCollection<string> suppressed = composition != null ? composition.SuppressedLegacyLayerIds : null;

            FestivalPresentationPolicy policy;
            if (authorityMode == HubAuthorityMode.GuestPending)
            {
                policy = FestivalPresentationPolicy.Suppress(scopeRoot, suppressed);
            }
            else if (authorityMode == HubAuthorityMode.RemoteReadOnly)
            {
                string festId = composition != null && composition.OverlayMode != HubFestivalOverlayMode.Off
                    ? composition.EffectiveFestivalId
                    : string.Empty;
                policy = string.IsNullOrEmpty(festId)
                    ? FestivalPresentationPolicy.Suppress(scopeRoot, suppressed)
                    : FestivalPresentationPolicy.Force(festId, composition.IsFestivalPeakDay, scopeRoot, suppressed);
            }
            else if (composition != null && composition.OverlayMode == HubFestivalOverlayMode.Off)
            {
                policy = FestivalPresentationPolicy.Suppress(scopeRoot, suppressed);
            }
            else if (composition != null && !string.IsNullOrEmpty(composition.EffectiveFestivalId))
            {
                // Always force the composition's explicit EffectiveFestivalId so generic Festival components
                // (FestivalMountPoint / FestivalActiveToggle / FestivalVisualSwap) stay strictly aligned with
                // the room's HubDecoration composition even if a Host's FestivalRuntime.Current is later cleared
                // by game-specific multiplayer calendar policies while composition/sourceKey stay unchanged.
                policy = FestivalPresentationPolicy.Force(composition.EffectiveFestivalId, composition.IsFestivalPeakDay, scopeRoot, suppressed);
            }
            else
            {
                policy = FestivalPresentationPolicy.FollowLocal(scopeRoot, suppressed);
            }

            if (_lease == null || _lease.IsDisposed)
                _lease = FestivalPresentationControl.PushLease(policy);
            else
                _lease.Update(policy);
        }

        private void ReleaseLease()
        {
            if (_lease != null)
            {
                _lease.Dispose();
                _lease = null;
            }
        }
    }
#endif
}
