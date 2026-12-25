using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    public enum HubSuspensionReason : byte
    {
        None = 0,
        SlotOverriddenByFestival = 1,
        ExclusiveGroupOverriddenByFestival = 2,
        OverlappedFestivalExclusionVolume = 3,
        ParentSuspendedByFestival = 4,
        AreaOverriddenByFestival = 5
    }

    public sealed class HubFestivalDecorationEntry
    {
        public string EntryId { get; }
        public HubPlacementKind Kind { get; }
        public string TargetId { get; }
        public HubAssetRef AssetRef { get; }
        public HubAssetRefKind AssetRefKind => AssetRef.Kind;
        public string DecorationId => AssetRef.AssetId;
        public string VariantId { get; }
        public HubLocalPose LocalPose { get; }
        public HubSlotFestivalPolicy? ExplicitPolicyOverride { get; }
        /// <summary>
        /// Optional legacy theme scene-dressing layer ID superseded by this unified HubDecoration entry
        /// (ensuring single-owner mounting with zero double-spawning).
        /// </summary>
        public string SourceLegacyLayerId { get; }

        public HubFestivalDecorationEntry(
            string entryId,
            HubPlacementKind kind,
            string targetId,
            string decorationId,
            HubLocalPose localPose,
            string variantId = null,
            HubSlotFestivalPolicy? explicitPolicyOverride = null,
            string sourceLegacyLayerId = null)
            : this(entryId, kind, targetId, HubAssetRef.Catalog(decorationId), localPose, variantId, explicitPolicyOverride, sourceLegacyLayerId)
        {
        }

        public HubFestivalDecorationEntry(
            string entryId,
            HubPlacementKind kind,
            string targetId,
            HubAssetRef assetRef,
            HubLocalPose localPose,
            string variantId = null,
            HubSlotFestivalPolicy? explicitPolicyOverride = null,
            string sourceLegacyLayerId = null)
        {
            if (string.IsNullOrWhiteSpace(entryId))
                throw new ArgumentException("EntryId is required and must be a stable unique identifier.", nameof(entryId));
            if (!assetRef.IsValid)
                throw new ArgumentException("A valid HubAssetRef (Catalog or FestivalPrefab) is required.", nameof(assetRef));

            EntryId = entryId.Trim();
            Kind = kind;
            TargetId = (targetId ?? string.Empty).Trim();
            AssetRef = assetRef;
            VariantId = (variantId ?? string.Empty).Trim();
            LocalPose = localPose;
            ExplicitPolicyOverride = explicitPolicyOverride;
            SourceLegacyLayerId = (sourceLegacyLayerId ?? string.Empty).Trim();
        }
    }

    public readonly struct HubFestivalExclusionVolume
    {
        public string VolumeId { get; }
        public HubBounds3 Bounds { get; }

        public HubFestivalExclusionVolume(string volumeId, HubBounds3 bounds)
        {
            VolumeId = (volumeId ?? string.Empty).Trim();
            Bounds = bounds;
        }
    }

    public sealed class HubFestivalLayerInput
    {
        public string FestivalId { get; }
        public bool IsPeakDay { get; }
        public string ThemeId { get; }
        public IReadOnlyList<HubFestivalDecorationEntry> Entries { get; }
        public IReadOnlyList<HubFestivalExclusionVolume> ExclusionVolumes { get; }
        public IReadOnlyList<string> SuppressedLegacyLayerIds { get; }

        public bool HasFestival => !string.IsNullOrEmpty(FestivalId);

        public HubFestivalLayerInput(
            string festivalId,
            bool isPeakDay = false,
            string themeId = null,
            IReadOnlyList<HubFestivalDecorationEntry> entries = null,
            IReadOnlyList<HubFestivalExclusionVolume> exclusionVolumes = null,
            IReadOnlyList<string> suppressedLegacyLayerIds = null)
        {
            FestivalId = (festivalId ?? string.Empty).Trim();
            IsPeakDay = isPeakDay;
            ThemeId = (themeId ?? string.Empty).Trim();
            Entries = entries ?? Array.Empty<HubFestivalDecorationEntry>();
            ExclusionVolumes = exclusionVolumes ?? Array.Empty<HubFestivalExclusionVolume>();

            // Automatically derive complete legacy-layer ownership set from both explicit IDs and matched entries.
            var merged = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (suppressedLegacyLayerIds != null)
            {
                for (int i = 0; i < suppressedLegacyLayerIds.Count; i++)
                {
                    string id = (suppressedLegacyLayerIds[i] ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(id) && seen.Add(id))
                        merged.Add(id);
                }
            }
            for (int i = 0; i < Entries.Count; i++)
            {
                string id = Entries[i]?.SourceLegacyLayerId;
                if (!string.IsNullOrEmpty(id) && seen.Add(id))
                    merged.Add(id);
            }
            merged.Sort(StringComparer.OrdinalIgnoreCase);
            SuppressedLegacyLayerIds = merged;
        }
    }

    /// <summary>
    /// Final resolved entry ready to mount in Unity or serialize into a <see cref="HubPresentationSnapshot"/>.
    /// </summary>
    public sealed class ResolvedDecorationEntry
    {
        public string InstanceKey { get; }
        public HubEntrySourceLayer SourceLayer { get; }
        public HubPlacementKind Kind { get; }
        public string TargetId { get; }
        public string ParentInstanceKey { get; }
        public HubAssetRefKind AssetRefKind { get; }
        public string DecorationId { get; }
        public HubAssetRef AssetRef => new HubAssetRef(AssetRefKind, DecorationId);
        public string VariantId { get; }
        public HubLocalPose LocalPose { get; }
        public ulong VisualFingerprint { get; }

        public ResolvedDecorationEntry(
            string instanceKey,
            HubEntrySourceLayer sourceLayer,
            HubPlacementKind kind,
            string targetId,
            string parentInstanceKey,
            string decorationId,
            string variantId,
            HubLocalPose localPose,
            HubAssetRefKind assetRefKind = HubAssetRefKind.Catalog)
        {
            InstanceKey = (instanceKey ?? string.Empty).Trim();
            SourceLayer = sourceLayer;
            Kind = kind;
            TargetId = (targetId ?? string.Empty).Trim();
            ParentInstanceKey = (parentInstanceKey ?? string.Empty).Trim();
            AssetRefKind = assetRefKind;
            DecorationId = (decorationId ?? string.Empty).Trim();
            VariantId = (variantId ?? string.Empty).Trim();
            LocalPose = localPose;
            VisualFingerprint = ComputeFingerprint(sourceLayer, kind, TargetId, ParentInstanceKey, assetRefKind, DecorationId, VariantId, localPose);
        }

        private static ulong ComputeFingerprint(
            HubEntrySourceLayer layer,
            HubPlacementKind kind,
            string targetId,
            string parentKey,
            HubAssetRefKind assetRefKind,
            string decoId,
            string variantId,
            HubLocalPose pose)
        {
            ulong h = HubHashUtility.FnvOffsetBasis;
            h = HubHashUtility.CombineByte(h, (byte)layer);
            h = HubHashUtility.CombineByte(h, (byte)kind);
            h = HubHashUtility.CombineByte(h, (byte)assetRefKind);
            h = HubHashUtility.CombineString(h, targetId);
            h = HubHashUtility.CombineString(h, parentKey);
            h = HubHashUtility.CombineString(h, decoId);
            h = HubHashUtility.CombineString(h, variantId);
            return HubHashUtility.CombinePose(h, pose);
        }
    }

    /// <summary>
    /// Personal placement temporarily hidden during an active festival (preserved intact in player save).
    /// Surfaced to edit UI so players always know why an item is temporarily yielded.
    /// </summary>
    public readonly struct SuspendedPersonalEntry
    {
        public string PlacementId { get; }
        public string TargetId { get; }
        public string DecorationId { get; }
        public HubSuspensionReason Reason { get; }
        public string BlockingFestivalId { get; }

        public SuspendedPersonalEntry(
            string placementId,
            string targetId,
            string decorationId,
            HubSuspensionReason reason,
            string blockingFestivalId)
        {
            PlacementId = placementId ?? string.Empty;
            TargetId = targetId ?? string.Empty;
            DecorationId = decorationId ?? string.Empty;
            Reason = reason;
            BlockingFestivalId = blockingFestivalId ?? string.Empty;
        }
    }

    /// <summary>
    /// Deterministic, immutable composition result for one hub room.
    /// </summary>
    public sealed class ResolvedHubComposition
    {
        public string RoomBindingId { get; }
        public string EffectiveBaseThemeId { get; }
        public string EffectiveFestivalId { get; }
        public bool IsFestivalPeakDay { get; }
        public HubFestivalOverlayMode OverlayMode { get; }
        public IReadOnlyList<ResolvedDecorationEntry> Entries { get; }
        public IReadOnlyList<SuspendedPersonalEntry> SuspendedPersonalEntries { get; }
        /// <summary>
        /// Legacy theme scene-dressing layer IDs whose spatial ownership is claimed by HubDecoration for this room
        /// (whether currently shown or intentionally hidden via PersonalOverridesFestival / AtmosphereOnly / Off).
        /// Legacy theme sessions must skip these IDs so seasonal props never double-spawn or leak back.
        /// </summary>
        public IReadOnlyList<string> SuppressedLegacyLayerIds { get; }
        public ulong ContentHash { get; }
        /// <summary>
        /// Hash including non-visual metadata such as <see cref="SuspendedPersonalEntries"/> so UI status updates
        /// even when the rendered entry set did not change.
        /// </summary>
        public ulong MetadataHash { get; }

        public ResolvedHubComposition(
            string roomBindingId,
            string effectiveBaseThemeId,
            string effectiveFestivalId,
            bool isFestivalPeakDay,
            HubFestivalOverlayMode overlayMode,
            IReadOnlyList<ResolvedDecorationEntry> entries,
            IReadOnlyList<SuspendedPersonalEntry> suspendedPersonalEntries,
            IReadOnlyList<string> suppressedLegacyLayerIds = null)
        {
            RoomBindingId = (roomBindingId ?? string.Empty).Trim();
            EffectiveBaseThemeId = (effectiveBaseThemeId ?? string.Empty).Trim();
            EffectiveFestivalId = (effectiveFestivalId ?? string.Empty).Trim();
            IsFestivalPeakDay = isFestivalPeakDay;
            OverlayMode = overlayMode;
            Entries = entries ?? Array.Empty<ResolvedDecorationEntry>();
            SuspendedPersonalEntries = suspendedPersonalEntries ?? Array.Empty<SuspendedPersonalEntry>();
            SuppressedLegacyLayerIds = suppressedLegacyLayerIds ?? Array.Empty<string>();
            ContentHash = ComputeHash();
            MetadataHash = ComputeMetadataHash(ContentHash);
        }

        public ResolvedHubComposition WithSuppressedLegacyLayerIds(IReadOnlyList<string> suppressedLegacyLayerIds) =>
            new ResolvedHubComposition(
                RoomBindingId,
                EffectiveBaseThemeId,
                EffectiveFestivalId,
                IsFestivalPeakDay,
                OverlayMode,
                Entries,
                SuspendedPersonalEntries,
                suppressedLegacyLayerIds);

        public bool IsPersonalPlacementSuspended(string placementId, out SuspendedPersonalEntry info)
        {
            info = default;
            if (string.IsNullOrWhiteSpace(placementId))
                return false;

            for (int i = 0; i < SuspendedPersonalEntries.Count; i++)
            {
                if (string.Equals(SuspendedPersonalEntries[i].PlacementId, placementId, StringComparison.OrdinalIgnoreCase))
                {
                    info = SuspendedPersonalEntries[i];
                    return true;
                }
            }
            return false;
        }

        private ulong ComputeHash()
        {
            ulong h = HubHashUtility.FnvOffsetBasis;
            h = HubHashUtility.CombineString(h, RoomBindingId);
            h = HubHashUtility.CombineString(h, EffectiveBaseThemeId);
            h = HubHashUtility.CombineString(h, EffectiveFestivalId);
            h = HubHashUtility.CombineByte(h, IsFestivalPeakDay ? (byte)1 : (byte)0);
            h = HubHashUtility.CombineByte(h, (byte)OverlayMode);
            h = HubHashUtility.CombineInt32(h, Entries.Count);
            for (int i = 0; i < Entries.Count; i++)
            {
                h = HubHashUtility.CombineString(h, Entries[i].InstanceKey);
                h = HubHashUtility.CombineUInt32(h, (uint)(Entries[i].VisualFingerprint & 0xFFFFFFFFUL));
                h = HubHashUtility.CombineUInt32(h, (uint)(Entries[i].VisualFingerprint >> 32));
            }
            h = HubHashUtility.CombineInt32(h, SuppressedLegacyLayerIds.Count);
            for (int i = 0; i < SuppressedLegacyLayerIds.Count; i++)
                h = HubHashUtility.CombineString(h, SuppressedLegacyLayerIds[i]);
            return h;
        }

        private ulong ComputeMetadataHash(ulong baseHash)
        {
            ulong h = HubHashUtility.CombineInt32(baseHash, SuspendedPersonalEntries.Count);
            for (int i = 0; i < SuspendedPersonalEntries.Count; i++)
            {
                var s = SuspendedPersonalEntries[i];
                h = HubHashUtility.CombineString(h, s.PlacementId);
                h = HubHashUtility.CombineString(h, s.TargetId);
                h = HubHashUtility.CombineString(h, s.DecorationId);
                h = HubHashUtility.CombineByte(h, (byte)s.Reason);
                h = HubHashUtility.CombineString(h, s.BlockingFestivalId);
            }
            return h;
        }
    }

    /// <summary>
    /// Pure deterministic composer that merges Base Default slots, Personal Layout, and Festival Layers
    /// using per-slot conflict policies and festival exclusion volumes without mutating player save data.
    /// </summary>
    public static class HubLayerComposer
    {
        public static ResolvedHubComposition Compose(
            HubRoomDescriptor room,
            HubRoomLayout personalLayout,
            HubFestivalLayerInput festivalLayer,
            HubFestivalOverlayMode overlayMode = HubFestivalOverlayMode.BlendWithPolicy,
            HubDecorationCatalog catalog = null)
        {
            if (room == null)
                throw new ArgumentNullException(nameof(room));

            string baseTheme = personalLayout != null && !string.IsNullOrWhiteSpace(personalLayout.BaseThemeId)
                ? personalLayout.BaseThemeId.Trim()
                : room.DefaultBaseThemeId;

            bool festivalActive = festivalLayer != null && festivalLayer.HasFestival && overlayMode != HubFestivalOverlayMode.Off;
            bool includeFestivalObjects = festivalActive && overlayMode == HubFestivalOverlayMode.BlendWithPolicy;

            string effectiveFestivalId = festivalActive ? festivalLayer.FestivalId : string.Empty;
            bool effectivePeak = festivalActive && festivalLayer.IsPeakDay;

            // Index personal slots & groups
            var personalSlotIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var personalPlacements = personalLayout != null ? personalLayout.Placements : (IReadOnlyList<DecorationPlacement>)Array.Empty<DecorationPlacement>();
            for (int i = 0; i < personalPlacements.Count; i++)
            {
                var p = personalPlacements[i];
                if (p.Kind == HubPlacementKind.Slot && !string.IsNullOrEmpty(p.TargetId))
                    personalSlotIds.Add(p.TargetId);
            }

            // Determine which festival entries are structurally valid for this room, which are admitted,
            // and which legacy layers HubDecoration legitimately claims ownership over.
            var festivalOverridingSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var festivalOverridingGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var festivalOverridingTrackIntervals = new List<(string trackId, float min, float max)>();
            var festivalOverridingZoneBoxes = new List<(string zoneId, HubBounds3 box)>();
            var admittedFestivalEntries = new List<HubFestivalDecorationEntry>();
            var claimedSuppressedLegacy = new List<string>();
            var claimedSuppressedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void ClaimLegacyLayer(string layerId)
            {
                if (!string.IsNullOrWhiteSpace(layerId))
                {
                    string trimmed = layerId.Trim();
                    if (claimedSuppressedSet.Add(trimmed))
                        claimedSuppressedLegacy.Add(trimmed);
                }
            }

            if (festivalLayer != null && festivalLayer.HasFestival && festivalLayer.Entries != null)
            {
                for (int i = 0; i < festivalLayer.Entries.Count; i++)
                {
                    var fe = festivalLayer.Entries[i];
                    if (fe == null || string.IsNullOrWhiteSpace(fe.EntryId) || string.IsNullOrWhiteSpace(fe.TargetId) ||
                        string.IsNullOrWhiteSpace(fe.AssetRef.AssetId) || !fe.LocalPose.IsFinite)
                        continue;

                    // Festival entries have no parent placement; reject AttachedSurface and invalid kinds.
                    if (fe.Kind != HubPlacementKind.Slot && fe.Kind != HubPlacementKind.Track && fe.Kind != HubPlacementKind.Zone)
                        continue;

                    if (fe.AssetRefKind == HubAssetRefKind.FestivalPrefab)
                    {
                        if (!HubPresentationSnapshotCodec.TryParseFestivalAssetKey(fe.AssetRef.AssetId, out string keyFest, out _) ||
                            !string.Equals(keyFest, festivalLayer.FestivalId, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }

                    if (fe.Kind == HubPlacementKind.Slot)
                    {
                        if (!room.TryGetSlot(fe.TargetId, out HubSlotDescriptor slot))
                            continue;

                        ClaimLegacyLayer(fe.SourceLegacyLayerId);
                        if (!includeFestivalObjects)
                            continue;

                        HubSlotFestivalPolicy policy = fe.ExplicitPolicyOverride ?? slot.FestivalPolicy;
                        bool hasPersonal = personalSlotIds.Contains(slot.SlotId);

                        if (policy == HubSlotFestivalPolicy.PersonalOverridesFestival && hasPersonal)
                            continue;

                        if (policy == HubSlotFestivalPolicy.FestivalOverridesPersonal)
                        {
                            festivalOverridingSlots.Add(slot.SlotId);
                            if (!string.IsNullOrEmpty(slot.ExclusiveGroup))
                                festivalOverridingGroups.Add(slot.ExclusiveGroup);
                        }
                    }
                    else if (fe.Kind == HubPlacementKind.Track)
                    {
                        if (!room.TryGetTrack(fe.TargetId, out HubTrackDescriptor track))
                            continue;

                        ClaimLegacyLayer(fe.SourceLegacyLayerId);
                        if (!includeFestivalObjects)
                            continue;

                        HubSlotFestivalPolicy policy = fe.ExplicitPolicyOverride ?? track.FestivalPolicy;
                        ComputeFestivalTrackInterval(track, fe, catalog, out float fMin, out float fMax);

                        if (policy == HubSlotFestivalPolicy.PersonalOverridesFestival &&
                            HasOverlappingPersonalTrackItem(track, personalPlacements, catalog, fMin, fMax))
                            continue;

                        if (policy == HubSlotFestivalPolicy.FestivalOverridesPersonal)
                            festivalOverridingTrackIntervals.Add((track.TrackId, fMin, fMax));
                    }
                    else if (fe.Kind == HubPlacementKind.Zone)
                    {
                        if (!room.TryGetZone(fe.TargetId, out HubZoneDescriptor zone))
                            continue;

                        ClaimLegacyLayer(fe.SourceLegacyLayerId);
                        if (!includeFestivalObjects)
                            continue;

                        HubSlotFestivalPolicy policy = fe.ExplicitPolicyOverride ?? zone.FestivalPolicy;
                        HubBounds3 fBox = ComputeFestivalZoneBox(zone, fe, catalog);

                        if (policy == HubSlotFestivalPolicy.PersonalOverridesFestival &&
                            HasOverlappingPersonalZoneItem(zone, personalPlacements, catalog, fBox))
                            continue;

                        if (policy == HubSlotFestivalPolicy.FestivalOverridesPersonal)
                            festivalOverridingZoneBoxes.Add((zone.ZoneId, fBox));
                    }

                    admittedFestivalEntries.Add(fe);
                }
            }

            // Evaluate personal placements for suspension (never mutating personalLayout)
            var suspendedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var suspendedList = new List<SuspendedPersonalEntry>();
            var activePersonal = new List<DecorationPlacement>();

            // Pass 1: direct slot / group / track / zone / exclusion-volume checks
            for (int i = 0; i < personalPlacements.Count; i++)
            {
                var p = personalPlacements[i];
                if (includeFestivalObjects)
                {
                    if (p.Kind == HubPlacementKind.Slot)
                    {
                        if (festivalOverridingSlots.Contains(p.TargetId))
                        {
                            suspendedIds.Add(p.PlacementId);
                            suspendedList.Add(new SuspendedPersonalEntry(
                                p.PlacementId, p.TargetId, p.DecorationId, HubSuspensionReason.SlotOverriddenByFestival, effectiveFestivalId));
                            continue;
                        }

                        if (room.TryGetSlot(p.TargetId, out HubSlotDescriptor slot) &&
                            !string.IsNullOrEmpty(slot.ExclusiveGroup) &&
                            festivalOverridingGroups.Contains(slot.ExclusiveGroup))
                        {
                            suspendedIds.Add(p.PlacementId);
                            suspendedList.Add(new SuspendedPersonalEntry(
                                p.PlacementId, p.TargetId, p.DecorationId, HubSuspensionReason.ExclusiveGroupOverriddenByFestival, effectiveFestivalId));
                            continue;
                        }
                    }
                    else if (p.Kind == HubPlacementKind.Track &&
                             festivalOverridingTrackIntervals.Count > 0 &&
                             room.TryGetTrack(p.TargetId, out HubTrackDescriptor track) &&
                             IsOverlappingFestivalTrack(track, p, catalog, festivalOverridingTrackIntervals))
                    {
                        suspendedIds.Add(p.PlacementId);
                        suspendedList.Add(new SuspendedPersonalEntry(
                            p.PlacementId, p.TargetId, p.DecorationId, HubSuspensionReason.AreaOverriddenByFestival, effectiveFestivalId));
                        continue;
                    }
                    else if (p.Kind == HubPlacementKind.Zone &&
                             festivalOverridingZoneBoxes.Count > 0 &&
                             room.TryGetZone(p.TargetId, out HubZoneDescriptor zone) &&
                             IsOverlappingFestivalZone(zone, p, catalog, festivalOverridingZoneBoxes))
                    {
                        suspendedIds.Add(p.PlacementId);
                        suspendedList.Add(new SuspendedPersonalEntry(
                            p.PlacementId, p.TargetId, p.DecorationId, HubSuspensionReason.AreaOverriddenByFestival, effectiveFestivalId));
                        continue;
                    }

                    if (festivalLayer.ExclusionVolumes != null && festivalLayer.ExclusionVolumes.Count > 0 &&
                        p.Kind != HubPlacementKind.AttachedSurface &&
                        IsOverlappingExclusionVolume(room, p, festivalLayer.ExclusionVolumes, catalog))
                    {
                        suspendedIds.Add(p.PlacementId);
                        suspendedList.Add(new SuspendedPersonalEntry(
                            p.PlacementId, p.TargetId, p.DecorationId, HubSuspensionReason.OverlappedFestivalExclusionVolume, effectiveFestivalId));
                        continue;
                    }
                }

                activePersonal.Add(p);
            }

            // Pass 2: cascade suspension to stacked children whose parent was suspended
            if (suspendedIds.Count > 0)
            {
                bool propagated;
                do
                {
                    propagated = false;
                    for (int i = activePersonal.Count - 1; i >= 0; i--)
                    {
                        var p = activePersonal[i];
                        if (!string.IsNullOrEmpty(p.ParentPlacementId) && suspendedIds.Contains(p.ParentPlacementId))
                        {
                            suspendedIds.Add(p.PlacementId);
                            suspendedList.Add(new SuspendedPersonalEntry(
                                p.PlacementId, p.TargetId, p.DecorationId, HubSuspensionReason.ParentSuspendedByFestival, effectiveFestivalId));
                            activePersonal.RemoveAt(i);
                            propagated = true;
                        }
                    }
                } while (propagated);
            }

            // Sort personal placements topologically (roots first, then children, deterministic by PlacementId)
            var orderedPersonal = OrderTopologically(activePersonal);

            // Build final resolved entry list
            var resolved = new List<ResolvedDecorationEntry>(orderedPersonal.Count + admittedFestivalEntries.Count + room.Slots.Count);
            var occupiedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < orderedPersonal.Count; i++)
            {
                var p = orderedPersonal[i];
                if (p.Kind == HubPlacementKind.Slot)
                    occupiedSlots.Add(p.TargetId);

                string parentKey = string.IsNullOrEmpty(p.ParentPlacementId) ? string.Empty : "personal:" + p.ParentPlacementId;
                resolved.Add(new ResolvedDecorationEntry(
                    instanceKey: "personal:" + p.PlacementId,
                    sourceLayer: HubEntrySourceLayer.Personal,
                    kind: p.Kind,
                    targetId: p.TargetId,
                    parentInstanceKey: parentKey,
                    decorationId: p.DecorationId,
                    variantId: p.VariantId,
                    localPose: p.LocalPose));
            }

            for (int i = 0; i < admittedFestivalEntries.Count; i++)
            {
                var fe = admittedFestivalEntries[i];
                if (fe.Kind == HubPlacementKind.Slot)
                    occupiedSlots.Add(fe.TargetId);

                resolved.Add(new ResolvedDecorationEntry(
                    instanceKey: $"festival:{effectiveFestivalId}:{fe.EntryId}",
                    sourceLayer: HubEntrySourceLayer.Festival,
                    kind: fe.Kind,
                    targetId: fe.TargetId,
                    parentInstanceKey: string.Empty,
                    decorationId: fe.AssetRef.AssetId,
                    variantId: fe.VariantId,
                    localPose: fe.LocalPose,
                    assetRefKind: fe.AssetRefKind));
            }

            // Default slot fallback items for still-unoccupied slots
            for (int i = 0; i < room.Slots.Count; i++)
            {
                var slot = room.Slots[i];
                if (string.IsNullOrEmpty(slot.DefaultDecorationId) || occupiedSlots.Contains(slot.SlotId))
                    continue;

                resolved.Add(new ResolvedDecorationEntry(
                    instanceKey: "default:" + slot.SlotId,
                    sourceLayer: HubEntrySourceLayer.Default,
                    kind: HubPlacementKind.Slot,
                    targetId: slot.SlotId,
                    parentInstanceKey: string.Empty,
                    decorationId: slot.DefaultDecorationId,
                    variantId: slot.DefaultVariantId,
                    localPose: HubLocalPose.Identity,
                    assetRefKind: HubAssetRefKind.Catalog));
            }

            // Also include any explicit room-level SuppressedLegacyLayerIds that were not attached to invalid entries
            if (festivalLayer != null && festivalLayer.HasFestival && festivalLayer.SuppressedLegacyLayerIds != null)
            {
                var invalidEntryLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (festivalLayer.Entries != null)
                {
                    for (int i = 0; i < festivalLayer.Entries.Count; i++)
                    {
                        var fe = festivalLayer.Entries[i];
                        if (fe != null && !string.IsNullOrWhiteSpace(fe.SourceLegacyLayerId) && !claimedSuppressedSet.Contains(fe.SourceLegacyLayerId.Trim()))
                            invalidEntryLayers.Add(fe.SourceLegacyLayerId.Trim());
                    }
                }
                for (int i = 0; i < festivalLayer.SuppressedLegacyLayerIds.Count; i++)
                {
                    string lid = festivalLayer.SuppressedLegacyLayerIds[i];
                    if (!string.IsNullOrWhiteSpace(lid) && !invalidEntryLayers.Contains(lid.Trim()))
                        ClaimLegacyLayer(lid);
                }
            }

            IReadOnlyList<string> suppressedLegacy =
                claimedSuppressedLegacy.Count > 0
                    ? claimedSuppressedLegacy
                    : Array.Empty<string>();

            return new ResolvedHubComposition(
                room.RoomBindingId,
                baseTheme,
                effectiveFestivalId,
                effectivePeak,
                overlayMode,
                resolved,
                suspendedList,
                suppressedLegacy);
        }

        private static void ComputeFestivalTrackInterval(
            HubTrackDescriptor track,
            HubFestivalDecorationEntry fe,
            HubDecorationCatalog catalog,
            out float min,
            out float max)
        {
            HubVec3 size = fe.AssetRefKind == HubAssetRefKind.Catalog && catalog != null && catalog.TryGet(fe.DecorationId, out DecorationSpec spec)
                ? spec.FootprintSize
                : HubVec3.One;
            float margin = fe.AssetRefKind == HubAssetRefKind.Catalog && catalog != null && catalog.TryGet(fe.DecorationId, out DecorationSpec mSpec)
                ? mSpec.ClearanceMargin
                : 0f;
            track.ComputeProjectedInterval(fe.LocalPose, size, margin, out min, out max);
        }

        private static bool HasOverlappingPersonalTrackItem(
            HubTrackDescriptor track,
            IReadOnlyList<DecorationPlacement> personalPlacements,
            HubDecorationCatalog catalog,
            float fMin,
            float fMax)
        {
            for (int i = 0; i < personalPlacements.Count; i++)
            {
                var p = personalPlacements[i];
                if (p.Kind != HubPlacementKind.Track || !string.Equals(p.TargetId, track.TrackId, StringComparison.OrdinalIgnoreCase))
                    continue;
                HubVec3 size = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec spec) ? spec.FootprintSize : HubVec3.One;
                float margin = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec mSpec) ? mSpec.ClearanceMargin : 0f;
                track.ComputeProjectedInterval(p.LocalPose, size, margin, out float pMin, out float pMax);
                if (fMin < pMax - 0.001f && fMax > pMin + 0.001f)
                    return true;
            }
            return false;
        }

        private static bool IsOverlappingFestivalTrack(
            HubTrackDescriptor track,
            DecorationPlacement p,
            HubDecorationCatalog catalog,
            List<(string trackId, float min, float max)> intervals)
        {
            HubVec3 size = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec spec) ? spec.FootprintSize : HubVec3.One;
            float margin = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec mSpec) ? mSpec.ClearanceMargin : 0f;
            track.ComputeProjectedInterval(p.LocalPose, size, margin, out float pMin, out float pMax);
            for (int i = 0; i < intervals.Count; i++)
            {
                if (!string.Equals(intervals[i].trackId, track.TrackId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (pMin < intervals[i].max - 0.001f && pMax > intervals[i].min + 0.001f)
                    return true;
            }
            return false;
        }

        private static HubBounds3 ComputeFestivalZoneBox(
            HubZoneDescriptor zone,
            HubFestivalDecorationEntry fe,
            HubDecorationCatalog catalog)
        {
            HubVec3 size = fe.AssetRefKind == HubAssetRefKind.Catalog && catalog != null && catalog.TryGet(fe.DecorationId, out DecorationSpec spec)
                ? spec.FootprintSize
                : HubVec3.One;
            float margin = fe.AssetRefKind == HubAssetRefKind.Catalog && catalog != null && catalog.TryGet(fe.DecorationId, out DecorationSpec mSpec)
                ? mSpec.ClearanceMargin
                : 0f;
            return HubBounds3.ComputeFootprint(fe.LocalPose, size, zone.Orientation, margin);
        }

        private static bool HasOverlappingPersonalZoneItem(
            HubZoneDescriptor zone,
            IReadOnlyList<DecorationPlacement> personalPlacements,
            HubDecorationCatalog catalog,
            HubBounds3 fBox)
        {
            for (int i = 0; i < personalPlacements.Count; i++)
            {
                var p = personalPlacements[i];
                if (p.Kind != HubPlacementKind.Zone || !string.Equals(p.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                    continue;
                HubVec3 size = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec spec) ? spec.FootprintSize : HubVec3.One;
                float margin = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec mSpec) ? mSpec.ClearanceMargin : 0f;
                HubBounds3 pBox = HubBounds3.ComputeFootprint(p.LocalPose, size, zone.Orientation, margin);
                if (fBox.Intersects(pBox))
                    return true;
            }
            return false;
        }

        private static bool IsOverlappingFestivalZone(
            HubZoneDescriptor zone,
            DecorationPlacement p,
            HubDecorationCatalog catalog,
            List<(string zoneId, HubBounds3 box)> boxes)
        {
            HubVec3 size = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec spec) ? spec.FootprintSize : HubVec3.One;
            float margin = catalog != null && catalog.TryGet(p.DecorationId, out DecorationSpec mSpec) ? mSpec.ClearanceMargin : 0f;
            HubBounds3 pBox = HubBounds3.ComputeFootprint(p.LocalPose, size, zone.Orientation, margin);
            for (int i = 0; i < boxes.Count; i++)
            {
                if (!string.Equals(boxes[i].zoneId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (pBox.Intersects(boxes[i].box))
                    return true;
            }
            return false;
        }

        private static bool IsOverlappingExclusionVolume(
            HubRoomDescriptor room,
            DecorationPlacement placement,
            IReadOnlyList<HubFestivalExclusionVolume> volumes,
            HubDecorationCatalog catalog)
        {
            HubVec3 size = catalog != null && catalog.TryGet(placement.DecorationId, out DecorationSpec spec)
                ? spec.FootprintSize
                : HubVec3.One;
            HubBounds3 box;
            if (placement.Kind == HubPlacementKind.Slot && room.TryGetSlot(placement.TargetId, out HubSlotDescriptor slot))
            {
                // Respect slot policy if explicitly PersonalOverridesFestival
                if (slot.FestivalPolicy == HubSlotFestivalPolicy.PersonalOverridesFestival)
                    return false;
                box = slot.ComputeRoomLocalFootprint(placement.LocalPose, size, 0f, HubZoneOrientation.FloorXZ);
            }
            else if (placement.Kind == HubPlacementKind.Track && room.TryGetTrack(placement.TargetId, out HubTrackDescriptor track))
            {
                if (track.FestivalPolicy == HubSlotFestivalPolicy.PersonalOverridesFestival)
                    return false;
                box = HubBounds3.ComputeFootprint(placement.LocalPose, size);
            }
            else if (placement.Kind == HubPlacementKind.Zone && room.TryGetZone(placement.TargetId, out HubZoneDescriptor zone))
            {
                if (zone.FestivalPolicy == HubSlotFestivalPolicy.PersonalOverridesFestival)
                    return false;
                box = HubBounds3.ComputeFootprint(placement.LocalPose, size, zone.Orientation);
            }
            else
            {
                box = HubBounds3.ComputeFootprint(placement.LocalPose, size);
            }

            for (int i = 0; i < volumes.Count; i++)
            {
                if (box.Intersects(volumes[i].Bounds))
                    return true;
            }

            return false;
        }

        private static List<DecorationPlacement> OrderTopologically(List<DecorationPlacement> placements)
        {
            var result = new List<DecorationPlacement>(placements.Count);
            var remaining = new List<DecorationPlacement>(placements);
            remaining.Sort((a, b) => string.Compare(a.PlacementId, b.PlacementId, StringComparison.OrdinalIgnoreCase));

            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool progress = true;
            while (remaining.Count > 0 && progress)
            {
                progress = false;
                for (int i = 0; i < remaining.Count; i++)
                {
                    var p = remaining[i];
                    if (string.IsNullOrEmpty(p.ParentPlacementId) || emitted.Contains(p.ParentPlacementId))
                    {
                        result.Add(p);
                        emitted.Add(p.PlacementId);
                        remaining.RemoveAt(i);
                        i--;
                        progress = true;
                    }
                }
            }

            // Append any orphaned entries deterministically so nothing is silently dropped.
            for (int i = 0; i < remaining.Count; i++)
                result.Add(remaining[i]);

            return result;
        }
    }
}
