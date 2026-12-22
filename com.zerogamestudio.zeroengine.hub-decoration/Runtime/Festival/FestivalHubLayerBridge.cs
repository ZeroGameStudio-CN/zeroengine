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
    /// can declare seasonal slot/track/zone decorations and festival exclusion volumes that blend cleanly
    /// with personal hub decorations via <see cref="HubLayerComposer"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "FestivalHubDecorationLayer", menuName = "ZeroEngine/Hub Decoration/Festival Layer Extension")]
    public sealed class FestivalHubLayerExtension : ScriptableObject
    {
        [Serializable]
        public struct FestivalDecorationRule
        {
            public string entryId;
            public string requiredRoomTag;
            public HubPlacementKind kind;
            public string targetId;
            public string decorationId;
            public string variantId;
            public Vector3 localPosition;
            public Vector3 localEulerAngles;
            public Vector3 localScale;
            public bool flipX;
            public bool overrideSlotPolicy;
            public HubSlotFestivalPolicy explicitPolicy;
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

        public HubFestivalLayerInput BuildLayerInput(string festivalId, bool isPeakDay, IHubRoomBinding roomBinding)
        {
            var entries = new List<HubFestivalDecorationEntry>();
            if (decorationRules != null)
            {
                for (int i = 0; i < decorationRules.Length; i++)
                {
                    var rule = decorationRules[i];
                    if (string.IsNullOrWhiteSpace(rule.decorationId)) continue;
                    if (!MatchesRoom(roomBinding, rule.requiredRoomTag)) continue;

                    string id = string.IsNullOrWhiteSpace(rule.entryId) ? $"entry_{i}" : rule.entryId.Trim();
                    Vector3 scale = rule.localScale.sqrMagnitude > 1e-5f ? rule.localScale : Vector3.one;
                    var pose = new HubLocalPose(rule.localPosition.ToHub(), rule.localEulerAngles.ToHub(), scale.ToHub(), rule.flipX);
                    entries.Add(new HubFestivalDecorationEntry(
                        id,
                        rule.kind,
                        rule.targetId,
                        rule.decorationId,
                        pose,
                        rule.variantId,
                        rule.overrideSlotPolicy ? rule.explicitPolicy : (HubSlotFestivalPolicy?)null));
                }
            }

            var exclusions = new List<HubFestivalExclusionVolume>();
            if (exclusionRules != null)
            {
                for (int i = 0; i < exclusionRules.Length; i++)
                {
                    var ex = exclusionRules[i];
                    if (!MatchesRoom(roomBinding, ex.requiredRoomTag)) continue;
                    exclusions.Add(new HubFestivalExclusionVolume(
                        ex.volumeId,
                        new HubBounds3(ex.localMin.ToHub(), ex.localMax.ToHub())));
                }
            }

            return new HubFestivalLayerInput(festivalId, isPeakDay, ThemeId, entries, exclusions);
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

        private static bool MatchesRoom(IHubRoomBinding binding, string requiredTag)
        {
            if (string.IsNullOrWhiteSpace(requiredTag))
                return true;
            if (binding == null || binding.RoomTags == null)
                return false;

            string trimmed = requiredTag.Trim();
            for (int i = 0; i < binding.RoomTags.Count; i++)
            {
                if (string.Equals(binding.RoomTags[i], trimmed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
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
        public static HubFestivalLayerInput BuildFromSnapshot(
            FestivalSnapshot snapshot,
            FestivalCatalogAsset catalog,
            IHubRoomBinding roomBinding)
        {
            if (snapshot == null || !snapshot.HasActiveFestival || string.IsNullOrEmpty(snapshot.PrimaryFestivalId))
                return null;

            string primaryId = snapshot.PrimaryFestivalId;
            bool isPeak = snapshot.PrimaryFestival != null && snapshot.PrimaryFestival.IsPeakDay;

            if (catalog != null &&
                catalog.TryGetDefinition(primaryId, out FestivalDefinitionAsset def) &&
                def != null &&
                def.TryGetExtension<FestivalHubLayerExtension>(out var ext) &&
                ext != null)
            {
                return ext.BuildLayerInput(primaryId, isPeak, roomBinding);
            }

            return new HubFestivalLayerInput(primaryId, isPeak);
        }

        public static HubFestivalLayerInput BuildLocalOrNull(
            HubPresentationAuthorityController authority,
            FestivalCatalogAsset catalog,
            IHubRoomBinding roomBinding)
        {
            if (authority != null && authority.IsRemoteReadOnly)
                return null;

            if (!FestivalRuntime.IsInitialized)
                return null;

            return BuildFromSnapshot(FestivalRuntime.Current, catalog ?? FestivalRuntime.Catalog, roomBinding);
        }
    }
}
