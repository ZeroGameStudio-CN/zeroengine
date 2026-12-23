using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    /// <summary>
    /// One persisted player decoration placement inside a room.
    /// </summary>
    public sealed class DecorationPlacement
    {
        public string PlacementId { get; }
        public HubPlacementKind Kind { get; }
        public string TargetId { get; }
        public string ParentPlacementId { get; }
        public string DecorationId { get; }
        public string VariantId { get; }
        public HubLocalPose LocalPose { get; }

        public DecorationPlacement(
            string placementId,
            HubPlacementKind kind,
            string targetId,
            string decorationId,
            HubLocalPose localPose,
            string variantId = null,
            string parentPlacementId = null)
        {
            if (string.IsNullOrWhiteSpace(placementId))
                throw new ArgumentException("PlacementId is required.", nameof(placementId));
            if (string.IsNullOrWhiteSpace(decorationId))
                throw new ArgumentException("DecorationId is required.", nameof(decorationId));

            PlacementId = placementId.Trim();
            Kind = kind;
            TargetId = (targetId ?? string.Empty).Trim();
            ParentPlacementId = (parentPlacementId ?? string.Empty).Trim();
            DecorationId = decorationId.Trim();
            VariantId = (variantId ?? string.Empty).Trim();
            LocalPose = localPose;
        }

        public DecorationPlacement WithPose(HubLocalPose newPose) =>
            new DecorationPlacement(PlacementId, Kind, TargetId, DecorationId, newPose, VariantId, ParentPlacementId);

        public DecorationPlacement WithVariant(string newVariantId) =>
            new DecorationPlacement(PlacementId, Kind, TargetId, DecorationId, LocalPose, newVariantId, ParentPlacementId);

        public DecorationPlacement WithTarget(HubPlacementKind newKind, string newTargetId, HubLocalPose newPose, string newParentId = null) =>
            new DecorationPlacement(PlacementId, newKind, newTargetId, DecorationId, newPose, VariantId, newParentId);

        public DecorationPlacement Clone() =>
            new DecorationPlacement(PlacementId, Kind, TargetId, DecorationId, LocalPose, VariantId, ParentPlacementId);
    }

    /// <summary>
    /// Persisted player layout for a single hub room, including unknown-ID preservation for DLC/version safety.
    /// </summary>
    public sealed class HubRoomLayout
    {
        public string RoomBindingId { get; }
        public string BaseThemeId { get; set; }
        public List<DecorationPlacement> Placements { get; } = new List<DecorationPlacement>();

        /// <summary>
        /// Placements referencing DecorationIds absent from the current runtime catalog (e.g. disabled DLC/mod).
        /// Retained verbatim on save so players never lose items when switching environments.
        /// </summary>
        public List<DecorationPlacement> PreservedUnknownPlacements { get; } = new List<DecorationPlacement>();

        public HubRoomLayout(string roomBindingId, string baseThemeId = null)
        {
            if (string.IsNullOrWhiteSpace(roomBindingId))
                throw new ArgumentException("RoomBindingId is required.", nameof(roomBindingId));

            RoomBindingId = roomBindingId.Trim();
            BaseThemeId = (baseThemeId ?? string.Empty).Trim();
        }

        public DecorationPlacement FindByPlacementId(string placementId)
        {
            if (string.IsNullOrWhiteSpace(placementId)) return null;
            string id = placementId.Trim();
            for (int i = 0; i < Placements.Count; i++)
            {
                if (string.Equals(Placements[i].PlacementId, id, StringComparison.OrdinalIgnoreCase))
                    return Placements[i];
            }
            return null;
        }

        public DecorationPlacement FindByPlacementIdIncludingPreserved(string placementId)
        {
            var active = FindByPlacementId(placementId);
            if (active != null)
                return active;
            if (string.IsNullOrWhiteSpace(placementId))
                return null;
            string id = placementId.Trim();
            for (int i = 0; i < PreservedUnknownPlacements.Count; i++)
            {
                if (string.Equals(PreservedUnknownPlacements[i].PlacementId, id, StringComparison.OrdinalIgnoreCase))
                    return PreservedUnknownPlacements[i];
            }
            return null;
        }

        public bool ContainsPlacementId(string placementId) =>
            FindByPlacementIdIncludingPreserved(placementId) != null;

        /// <summary>
        /// Returns true if <paramref name="placementId"/> is used by any active placement, any preserved unknown placement,
        /// OR referenced as a <see cref="DecorationPlacement.ParentPlacementId"/> by any preserved unknown placement
        /// (preventing deleted parent IDs from being recycled and hijacking orphaned preserved children).
        /// </summary>
        public bool ContainsOrReferencesPlacementId(string placementId)
        {
            if (ContainsPlacementId(placementId))
                return true;
            if (string.IsNullOrWhiteSpace(placementId))
                return false;
            string id = placementId.Trim();
            for (int i = 0; i < PreservedUnknownPlacements.Count; i++)
            {
                if (string.Equals(PreservedUnknownPlacements[i].ParentPlacementId, id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public DecorationPlacement FindInSlot(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId)) return null;
            string id = slotId.Trim();
            for (int i = 0; i < Placements.Count; i++)
            {
                var p = Placements[i];
                if (p.Kind == HubPlacementKind.Slot && string.Equals(p.TargetId, id, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }

        public HubRoomLayout Clone()
        {
            var copy = new HubRoomLayout(RoomBindingId, BaseThemeId);
            for (int i = 0; i < Placements.Count; i++)
                copy.Placements.Add(Placements[i].Clone());
            for (int i = 0; i < PreservedUnknownPlacements.Count; i++)
                copy.PreservedUnknownPlacements.Add(PreservedUnknownPlacements[i].Clone());
            return copy;
        }
    }

    /// <summary>
    /// Named snapshot of all room layouts that a player can save and switch between.
    /// </summary>
    public sealed class HubLayoutPreset
    {
        public string PresetId { get; }
        public string DisplayName { get; set; }
        public Dictionary<string, HubRoomLayout> Rooms { get; } =
            new Dictionary<string, HubRoomLayout>(StringComparer.OrdinalIgnoreCase);

        public HubLayoutPreset(string presetId, string displayName = null)
        {
            if (string.IsNullOrWhiteSpace(presetId))
                throw new ArgumentException("PresetId is required.", nameof(presetId));

            PresetId = presetId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? PresetId : displayName.Trim();
        }

        public HubLayoutPreset Clone()
        {
            var copy = new HubLayoutPreset(PresetId, DisplayName);
            foreach (var kv in Rooms)
                copy.Rooms[kv.Key] = kv.Value.Clone();
            return copy;
        }
    }

    /// <summary>
    /// Top-level persisted player hub decoration document across all rooms and presets.
    /// </summary>
    public sealed class HubLayoutDocument
    {
        public const ushort CurrentSchemaVersion = 1;

        public ushort SchemaVersion { get; set; } = CurrentSchemaVersion;
        public uint Revision { get; set; } = 1;
        public string ActivePresetId { get; set; } = "default";
        public HubFestivalOverlayMode FestivalOverlayMode { get; set; } = HubFestivalOverlayMode.BlendWithPolicy;

        public Dictionary<string, HubRoomLayout> Rooms { get; } =
            new Dictionary<string, HubRoomLayout>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, HubLayoutPreset> Presets { get; } =
            new Dictionary<string, HubLayoutPreset>(StringComparer.OrdinalIgnoreCase);

        public HubRoomLayout GetOrCreateRoom(string roomBindingId, string defaultBaseThemeId = null)
        {
            if (string.IsNullOrWhiteSpace(roomBindingId))
                throw new ArgumentException("RoomBindingId is required.", nameof(roomBindingId));

            string key = roomBindingId.Trim();
            if (!Rooms.TryGetValue(key, out HubRoomLayout room))
            {
                room = new HubRoomLayout(key, defaultBaseThemeId);
                Rooms[key] = room;
            }
            return room;
        }

        public bool TryGetRoom(string roomBindingId, out HubRoomLayout room)
        {
            room = null;
            return !string.IsNullOrWhiteSpace(roomBindingId) && Rooms.TryGetValue(roomBindingId.Trim(), out room);
        }

        /// <summary>
        /// Partitions placements whose DecorationId is not in <paramref name="catalog"/> into
        /// <see cref="HubRoomLayout.PreservedUnknownPlacements"/> (and restores them automatically
        /// if the catalog later regains those IDs).
        /// </summary>
        public void ReconcileWithCatalog(HubDecorationCatalog catalog)
        {
            if (catalog == null)
                return;

            foreach (var room in Rooms.Values)
                ReconcileRoom(room, catalog);

            foreach (var preset in Presets.Values)
            {
                foreach (var room in preset.Rooms.Values)
                    ReconcileRoom(room, catalog);
            }
        }

        private static void ReconcileRoom(HubRoomLayout room, HubDecorationCatalog catalog)
        {
            for (int i = room.Placements.Count - 1; i >= 0; i--)
            {
                var p = room.Placements[i];
                if (!catalog.Contains(p.DecorationId))
                {
                    room.PreservedUnknownPlacements.Add(p);
                    room.Placements.RemoveAt(i);
                }
            }

            // 1. Deduplicate any pre-existing duplicate PlacementIds inside active Placements first.
            var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < room.PreservedUnknownPlacements.Count; i++)
            {
                if (!catalog.Contains(room.PreservedUnknownPlacements[i].DecorationId))
                    usedIds.Add(room.PreservedUnknownPlacements[i].PlacementId);
            }

            var activePrimaryById = new Dictionary<string, DecorationPlacement>(StringComparer.OrdinalIgnoreCase);
            var activeDuplicateRemaps = new Dictionary<string, List<DecorationPlacement>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < room.Placements.Count; i++)
            {
                var p = room.Placements[i];
                if (usedIds.Add(p.PlacementId))
                {
                    activePrimaryById[p.PlacementId] = p;
                }
                else
                {
                    string newId = AllocateUniqueReconcileId(p.PlacementId, usedIds);
                    var renamed = new DecorationPlacement(newId, p.Kind, p.TargetId, p.DecorationId, p.LocalPose, p.VariantId, p.ParentPlacementId);
                    room.Placements[i] = renamed;
                    if (!activeDuplicateRemaps.TryGetValue(p.PlacementId, out var dupList))
                    {
                        dupList = new List<DecorationPlacement>();
                        activeDuplicateRemaps[p.PlacementId] = dupList;
                    }
                    dupList.Add(renamed);
                }
            }

            // 2. Partition PreservedUnknownPlacements that are now known in catalog for restoration.
            var toRestore = new List<DecorationPlacement>();
            for (int i = room.PreservedUnknownPlacements.Count - 1; i >= 0; i--)
            {
                var p = room.PreservedUnknownPlacements[i];
                if (catalog.Contains(p.DecorationId))
                {
                    toRestore.Add(p);
                    room.PreservedUnknownPlacements.RemoveAt(i);
                }
            }

            if (toRestore.Count > 0)
            {
                toRestore.Reverse();
                var remappedIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var restoredByOriginalId = new Dictionary<string, DecorationPlacement>(StringComparer.OrdinalIgnoreCase);
                var resolvedRestored = new List<DecorationPlacement>(toRestore.Count);

                for (int i = 0; i < toRestore.Count; i++)
                {
                    var p = toRestore[i];
                    string finalId = p.PlacementId;
                    if (!usedIds.Add(finalId))
                    {
                        finalId = AllocateUniqueReconcileId(p.PlacementId, usedIds);
                        remappedIds[p.PlacementId] = finalId;
                    }

                    var resolved = finalId == p.PlacementId
                        ? p
                        : new DecorationPlacement(finalId, p.Kind, p.TargetId, p.DecorationId, p.LocalPose, p.VariantId, p.ParentPlacementId);
                    resolvedRestored.Add(resolved);
                    if (!restoredByOriginalId.ContainsKey(p.PlacementId))
                        restoredByOriginalId[p.PlacementId] = resolved;
                }

                // Remap restored & still-preserved children that pointed to renamed restored parents.
                if (remappedIds.Count > 0)
                {
                    for (int i = 0; i < resolvedRestored.Count; i++)
                    {
                        var p = resolvedRestored[i];
                        if (!string.IsNullOrEmpty(p.ParentPlacementId) && remappedIds.TryGetValue(p.ParentPlacementId, out string newParentId))
                            resolvedRestored[i] = p.WithTarget(p.Kind, p.TargetId, p.LocalPose, newParentId);
                    }
                    for (int i = 0; i < room.PreservedUnknownPlacements.Count; i++)
                    {
                        var p = room.PreservedUnknownPlacements[i];
                        if (!string.IsNullOrEmpty(p.ParentPlacementId) && remappedIds.TryGetValue(p.ParentPlacementId, out string newParentId))
                            room.PreservedUnknownPlacements[i] = p.WithTarget(p.Kind, p.TargetId, p.LocalPose, newParentId);
                    }

                    // Also inspect ALREADY-ACTIVE AttachedSurface children referencing a collided ID:
                    // if the restored item is the sole compatible surface parent (e.g. active 'chair' has no surface
                    // while restored 'table' provides the required surface), remap the active child cleanly to the
                    // restored parent; if genuinely ambiguous (both provide compatible surfaces), isolate the child
                    // into PreservedUnknownPlacements so deleting either item never silently destroys it.
                    for (int i = room.Placements.Count - 1; i >= 0; i--)
                    {
                        var child = room.Placements[i];
                        if (child.Kind != HubPlacementKind.AttachedSurface || string.IsNullOrEmpty(child.ParentPlacementId))
                            continue;
                        if (!remappedIds.TryGetValue(child.ParentPlacementId, out string restoredParentId))
                            continue;
                        if (!activePrimaryById.TryGetValue(child.ParentPlacementId, out var activeParent) ||
                            !restoredByOriginalId.TryGetValue(child.ParentPlacementId, out var restoredParent))
                            continue;

                        bool activeCanHost = CanParentHostChild(activeParent, child, catalog);
                        bool restoredCanHost = CanParentHostChild(restoredParent, child, catalog);

                        if (!activeCanHost && restoredCanHost)
                        {
                            room.Placements[i] = child.WithTarget(child.Kind, child.TargetId, child.LocalPose, restoredParentId);
                        }
                        else if (activeCanHost && restoredCanHost)
                        {
                            // True ambiguity between two valid surface parents sharing the same legacy ID:
                            // isolate child with an explicit quarantine marker so subsequent reconciles keep it isolated.
                            room.PreservedUnknownPlacements.Add(child.WithTarget(child.Kind, child.TargetId, child.LocalPose, $"__ambiguous__:{child.ParentPlacementId}"));
                            room.Placements.RemoveAt(i);
                        }
                    }
                }

                // Only promote restored AttachedSurface items whose parent exists among active/promoted placements;
                // orphaned/quarantined or still-unknown-parent children stay safely in PreservedUnknownPlacements.
                var promotedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < room.Placements.Count; i++)
                    promotedIds.Add(room.Placements[i].PlacementId);

                var pendingPromote = new List<DecorationPlacement>(resolvedRestored);
                bool progressed;
                do
                {
                    progressed = false;
                    for (int i = 0; i < pendingPromote.Count; i++)
                    {
                        var candidate = pendingPromote[i];
                        bool canPromote = candidate.Kind != HubPlacementKind.AttachedSurface ||
                            (!string.IsNullOrEmpty(candidate.ParentPlacementId) &&
                             !candidate.ParentPlacementId.StartsWith("__orphaned__:", StringComparison.OrdinalIgnoreCase) &&
                             !candidate.ParentPlacementId.StartsWith("__ambiguous__:", StringComparison.OrdinalIgnoreCase) &&
                             promotedIds.Contains(candidate.ParentPlacementId));
                        if (canPromote)
                        {
                            room.Placements.Add(candidate);
                            promotedIds.Add(candidate.PlacementId);
                            pendingPromote.RemoveAt(i);
                            i--;
                            progressed = true;
                        }
                    }
                } while (progressed);

                for (int i = 0; i < pendingPromote.Count; i++)
                    room.PreservedUnknownPlacements.Add(pendingPromote[i]);
            }

            // Re-associate active children whose parent collided among active duplicates when only a duplicate can host.
            if (activeDuplicateRemaps.Count > 0)
            {
                for (int i = 0; i < room.Placements.Count; i++)
                {
                    var child = room.Placements[i];
                    if (child.Kind != HubPlacementKind.AttachedSurface || string.IsNullOrEmpty(child.ParentPlacementId))
                        continue;
                    if (!activeDuplicateRemaps.TryGetValue(child.ParentPlacementId, out var dups))
                        continue;
                    if (activePrimaryById.TryGetValue(child.ParentPlacementId, out var primary) && CanParentHostChild(primary, child, catalog))
                        continue;
                    for (int d = 0; d < dups.Count; d++)
                    {
                        if (CanParentHostChild(dups[d], child, catalog))
                        {
                            room.Placements[i] = child.WithTarget(child.Kind, child.TargetId, child.LocalPose, dups[d].PlacementId);
                            break;
                        }
                    }
                }
            }
        }

        private static string AllocateUniqueReconcileId(string baseId, HashSet<string> usedIds)
        {
            int suffix = 1;
            string candidate;
            do
            {
                candidate = $"{baseId}_r{suffix++}";
            }
            while (!usedIds.Add(candidate));
            return candidate;
        }

        private static bool CanParentHostChild(DecorationPlacement parent, DecorationPlacement child, HubDecorationCatalog catalog)
        {
            if (parent == null || child == null || catalog == null)
                return false;
            if (!catalog.TryGet(parent.DecorationId, out DecorationSpec parentSpec) || !parentSpec.ProvidesSurface)
                return false;
            if (!catalog.TryGet(child.DecorationId, out DecorationSpec childSpec))
                return true;
            return childSpec.RequiredSurfaceTags.Count == 0 ||
                   HubDescriptorHelpers.ContainsTag(childSpec.RequiredSurfaceTags, parentSpec.ProvidedSurfaceTag);
        }

        public int CountGlobalPlacements(string decorationId, string ignorePlacementId = null)
        {
            if (string.IsNullOrWhiteSpace(decorationId))
                return 0;

            int count = 0;
            foreach (var room in Rooms.Values)
            {
                for (int i = 0; i < room.Placements.Count; i++)
                {
                    var p = room.Placements[i];
                    if (!string.IsNullOrEmpty(ignorePlacementId) &&
                        string.Equals(p.PlacementId, ignorePlacementId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.Equals(p.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                        count++;
                }
            }
            return count;
        }

        public int CountGlobalPlacementsExcludingSet(string decorationId, IReadOnlyCollection<string> ignorePlacementIds)
        {
            if (string.IsNullOrWhiteSpace(decorationId))
                return 0;

            int count = 0;
            foreach (var room in Rooms.Values)
            {
                for (int i = 0; i < room.Placements.Count; i++)
                {
                    var p = room.Placements[i];
                    if (ignorePlacementIds != null && ContainsIgnoreCase(ignorePlacementIds, p.PlacementId))
                        continue;

                    if (string.Equals(p.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                        count++;
                }
            }
            return count;
        }

        private static bool ContainsIgnoreCase(IReadOnlyCollection<string> set, string id)
        {
            if (set == null || string.IsNullOrEmpty(id))
                return false;
            if (set is HashSet<string> hs && Equals(hs.Comparer, StringComparer.OrdinalIgnoreCase))
                return hs.Contains(id);
            foreach (var item in set)
            {
                if (string.Equals(item, id, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public HubLayoutDocument Clone()
        {
            var copy = new HubLayoutDocument
            {
                SchemaVersion = SchemaVersion,
                Revision = Revision,
                ActivePresetId = ActivePresetId,
                FestivalOverlayMode = FestivalOverlayMode
            };
            foreach (var kv in Rooms)
                copy.Rooms[kv.Key] = kv.Value.Clone();
            foreach (var kv in Presets)
                copy.Presets[kv.Key] = kv.Value.Clone();
            return copy;
        }
    }

    public interface IHubLayoutStore
    {
        bool TryLoad(out HubLayoutDocument document);
        bool TrySave(HubLayoutDocument document);
    }

    /// <summary>
    /// Optional optimistic-concurrency extension for layout stores so concurrent edit sessions
    /// built on stale baseline revisions cannot silently overwrite newer commits.
    /// </summary>
    public interface IVersionedHubLayoutStore : IHubLayoutStore
    {
        bool HasStoredDocument { get; }
        uint StoredRevision { get; }
        bool TrySaveIfExpectedRevision(uint expectedRevision, HubLayoutDocument document, out uint actualRevision);
    }

    public sealed class InMemoryHubLayoutStore : IVersionedHubLayoutStore
    {
        private HubLayoutDocument _stored;
        public bool IsWriteProtected { get; set; }
        public int SaveCount { get; private set; }
        public bool HasStoredDocument => _stored != null;
        public uint StoredRevision => _stored != null ? _stored.Revision : 0u;

        public bool TryLoad(out HubLayoutDocument document)
        {
            if (_stored == null)
            {
                document = null;
                return false;
            }

            document = _stored.Clone();
            return true;
        }

        public bool TrySave(HubLayoutDocument document)
        {
            if (IsWriteProtected || document == null)
                return false;

            _stored = document.Clone();
            SaveCount++;
            return true;
        }

        public bool TrySaveIfExpectedRevision(uint expectedRevision, HubLayoutDocument document, out uint actualRevision)
        {
            actualRevision = StoredRevision;
            if (IsWriteProtected || document == null)
                return false;
            if (_stored != null && _stored.Revision != expectedRevision)
                return false;

            _stored = document.Clone();
            actualRevision = _stored.Revision;
            SaveCount++;
            return true;
        }
    }
}
