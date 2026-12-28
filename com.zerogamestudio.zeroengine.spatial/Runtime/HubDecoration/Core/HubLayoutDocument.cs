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

        // The caller owns both buffers and chooses the initial order. Compact unresolved
        // children in place, preserving their order, instead of shifting the tail on each removal.
        internal static List<DecorationPlacement> OrderForPlacement(List<DecorationPlacement> pending, HashSet<string> emitted)
        {
            if (!pending.Exists(p => !string.IsNullOrEmpty(p.ParentPlacementId))) return pending;
            var result = new List<DecorationPlacement>(pending.Count);
            emitted.Clear();
            while (pending.Count != 0)
            {
                int kept = 0;
                for (int i = 0; i < pending.Count; i++)
                {
                    var p = pending[i];
                    if (!string.IsNullOrEmpty(p.ParentPlacementId) && !emitted.Contains(p.ParentPlacementId))
                    {
                        if (i != kept) pending[kept] = p;
                        kept++;
                        continue;
                    }
                    result.Add(p);
                    emitted.Add(p.PlacementId);
                }
                if (kept == 0) break;
                if (kept == pending.Count)
                {
                    result.AddRange(pending); // Preserve orphans and cycles for diagnostics.
                    break;
                }
                pending.RemoveRange(kept, pending.Count - kept);
            }
            return result;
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
            // 1. Partition items whose DecorationId is unknown to the current catalog into stillUnknown,
            //    keeping known active + known preserved items as unified candidates for graph reconciliation.
            var knownCandidates = new List<DecorationPlacement>(room.Placements.Count + room.PreservedUnknownPlacements.Count);
            var stillUnknown = new List<DecorationPlacement>();
            var unknownIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < room.Placements.Count; i++)
            {
                var p = room.Placements[i];
                if (catalog.Contains(p.DecorationId))
                    knownCandidates.Add(p);
                else
                {
                    stillUnknown.Add(p);
                    unknownIds.Add(p.PlacementId);
                }
            }

            for (int i = 0; i < room.PreservedUnknownPlacements.Count; i++)
            {
                var p = room.PreservedUnknownPlacements[i];
                if (catalog.Contains(p.DecorationId))
                    knownCandidates.Add(p);
                else
                {
                    stillUnknown.Add(p);
                    unknownIds.Add(p.PlacementId);
                }
            }

            // 2. Deduplicate PlacementIds across ALL known candidates (active + restored) against unknownIds,
            //    recording every candidate sharing the same original PlacementId for parent disambiguation.
            var usedIds = new HashSet<string>(unknownIds, StringComparer.OrdinalIgnoreCase);
            var candidatesByOriginalId = new Dictionary<string, List<DecorationPlacement>>(StringComparer.OrdinalIgnoreCase);
            var deduplicated = new List<DecorationPlacement>(knownCandidates.Count);
            var originalIdByFinalId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < knownCandidates.Count; i++)
            {
                var p = knownCandidates[i];
                string origId = p.PlacementId;
                string finalId = origId;
                if (!usedIds.Add(finalId))
                    finalId = AllocateUniqueReconcileId(origId, usedIds);

                var resolved = string.Equals(finalId, origId, StringComparison.Ordinal)
                    ? p
                    : new DecorationPlacement(finalId, p.Kind, p.TargetId, p.DecorationId, p.LocalPose, p.VariantId, p.ParentPlacementId);

                deduplicated.Add(resolved);
                originalIdByFinalId[finalId] = origId;
                if (!candidatesByOriginalId.TryGetValue(origId, out var list))
                {
                    list = new List<DecorationPlacement>();
                    candidatesByOriginalId[origId] = list;
                }
                list.Add(resolved);
            }

            // 3. Resolve AttachedSurface parent links across the FULL parent-child graph:
            //    - Explicit __orphaned__: / __ambiguous__: markers remain quarantined.
            //    - If original ParentPlacementId is still in unknownIds (missing DLC parent) and has no known collision,
            //      keep its original ParentPlacementId intact so the dependent subtree stays preserved until the DLC returns.
            //    - If multiple candidates share original ParentPlacementId (active+active, active+restored, restored+restored,
            //      or known+unknown): rebind ONLY when there is a single unambiguous compatible host (and no unknown parent collision);
            //      otherwise quarantine the child with __ambiguous__: so deleting any parent never silently consumes it.
            var quarantinedIndices = new HashSet<int>();
            var resolvedGraph = new List<DecorationPlacement>(deduplicated.Count);

            for (int i = 0; i < deduplicated.Count; i++)
            {
                var item = deduplicated[i];
                if (item.Kind != HubPlacementKind.AttachedSurface)
                {
                    resolvedGraph.Add(item);
                    continue;
                }

                string parentRef = item.ParentPlacementId;
                if (string.IsNullOrEmpty(parentRef) ||
                    parentRef.StartsWith("__orphaned__:", StringComparison.OrdinalIgnoreCase) ||
                    parentRef.StartsWith("__ambiguous__:", StringComparison.OrdinalIgnoreCase))
                {
                    quarantinedIndices.Add(i);
                    resolvedGraph.Add(item);
                    continue;
                }

                bool hasUnknownWithSameId = unknownIds.Contains(parentRef);
                candidatesByOriginalId.TryGetValue(parentRef, out var parentCandidates);
                int candidateCount = parentCandidates != null ? parentCandidates.Count : 0;

                if (candidateCount == 0)
                {
                    // Parent is either missing-DLC (still in unknownIds) or deleted; preserve safely without promoting.
                    quarantinedIndices.Add(i);
                    resolvedGraph.Add(item);
                    continue;
                }

                if (candidateCount == 1 && !hasUnknownWithSameId)
                {
                    // Unique known parent (even if renamed during deduplication)
                    var sole = parentCandidates[0];
                    if (string.Equals(sole.PlacementId, item.PlacementId, StringComparison.OrdinalIgnoreCase))
                    {
                        quarantinedIndices.Add(i);
                        resolvedGraph.Add(item.WithTarget(item.Kind, item.TargetId, item.LocalPose, $"__orphaned__:{parentRef}"));
                    }
                    else
                    {
                        resolvedGraph.Add(string.Equals(sole.PlacementId, parentRef, StringComparison.Ordinal)
                            ? item
                            : item.WithTarget(item.Kind, item.TargetId, item.LocalPose, sole.PlacementId));
                    }
                    continue;
                }

                // Collision: >= 2 known candidates OR known + unknown parent sharing the same original ID.
                DecorationPlacement soleCompatible = null;
                int compatibleCount = 0;
                if (parentCandidates != null)
                {
                    for (int c = 0; c < parentCandidates.Count; c++)
                    {
                        var cand = parentCandidates[c];
                        if (string.Equals(cand.PlacementId, item.PlacementId, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (CanParentHostChild(cand, item, catalog))
                        {
                            compatibleCount++;
                            soleCompatible = cand;
                        }
                    }
                }

                if (compatibleCount == 1 && !hasUnknownWithSameId)
                {
                    resolvedGraph.Add(item.WithTarget(item.Kind, item.TargetId, item.LocalPose, soleCompatible.PlacementId));
                }
                else
                {
                    // True ambiguity (>= 2 compatible hosts, or collision with an unknown DLC parent) or 0 compatible hosts:
                    // quarantine so no single parent silently claims or cascade-deletes this child!
                    string marker = compatibleCount >= 2 || hasUnknownWithSameId
                        ? $"__ambiguous__:{parentRef}"
                        : $"__orphaned__:{parentRef}";
                    quarantinedIndices.Add(i);
                    resolvedGraph.Add(item.WithTarget(item.Kind, item.TargetId, item.LocalPose, marker));
                }
            }

            // 4. Iteratively promote non-quarantined placements whose parent chain is active & acyclic;
            //    any child whose parent was quarantined or missing-DLC remains safely in PreservedUnknownPlacements.
            room.Placements.Clear();
            room.PreservedUnknownPlacements.Clear();
            room.PreservedUnknownPlacements.AddRange(stillUnknown);

            var promotedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new List<DecorationPlacement>(resolvedGraph.Count);
            for (int i = 0; i < resolvedGraph.Count; i++)
            {
                if (quarantinedIndices.Contains(i))
                {
                    room.PreservedUnknownPlacements.Add(resolvedGraph[i]);
                }
                else if (resolvedGraph[i].Kind != HubPlacementKind.AttachedSurface)
                {
                    room.Placements.Add(resolvedGraph[i]);
                    promotedIds.Add(resolvedGraph[i].PlacementId);
                }
                else
                {
                    pending.Add(resolvedGraph[i]);
                }
            }

            bool progressed;
            do
            {
                progressed = false;
                for (int i = 0; i < pending.Count; i++)
                {
                    var cand = pending[i];
                    if (!string.IsNullOrEmpty(cand.ParentPlacementId) && promotedIds.Contains(cand.ParentPlacementId))
                    {
                        room.Placements.Add(cand);
                        promotedIds.Add(cand.PlacementId);
                        pending.RemoveAt(i);
                        i--;
                        progressed = true;
                    }
                }
            } while (progressed);

            for (int i = 0; i < pending.Count; i++)
                room.PreservedUnknownPlacements.Add(pending[i]);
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
