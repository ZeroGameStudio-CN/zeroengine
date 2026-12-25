using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    public enum PlacementFailureReason : byte
    {
        None = 0,
        ReadOnlyAuthority = 1,
        UnknownRoom = 2,
        UnknownDecoration = 3,
        UnknownTarget = 4,
        PlacementKindNotAllowed = 5,
        TagMismatch = 6,
        InsufficientStock = 7,
        MaxPerRoomExceeded = 8,
        MaxGlobalExceeded = 9,
        MaxRoomPlacementsExceeded = 10,
        ComplexityBudgetExceeded = 11,
        ExclusiveGroupConflict = 12,
        SlotOccupied = 13,
        OutOfBounds = 14,
        FootprintCollision = 15,
        InvalidPose = 16,
        RotationNotAllowed = 17,
        FlipNotAllowed = 18,
        ScaleOutOfRange = 19,
        VariantNotSupported = 20,
        ParentNotFound = 21,
        ParentProvidesNoSurface = 22,
        ParentSurfaceTagMismatch = 23,
        ParentCycleDetected = 24,
        ParentHasChildren = 25,
        StoreWriteRejected = 26,
        PresetNotFound = 27,
        DuplicatePlacementId = 28,
        DocumentLimitExceeded = 29,
        RevisionConflict = 30,
        InvalidTargetCombination = 31
    }

    public readonly struct PlacementValidationResult
    {
        public bool IsValid { get; }
        public PlacementFailureReason Reason { get; }
        public string ConflictingPlacementId { get; }
        public string Detail { get; }

        public static readonly PlacementValidationResult Valid =
            new PlacementValidationResult(true, PlacementFailureReason.None, string.Empty, string.Empty);

        public static PlacementValidationResult Fail(
            PlacementFailureReason reason,
            string detail = null,
            string conflictingPlacementId = null) =>
            new PlacementValidationResult(false, reason, conflictingPlacementId ?? string.Empty, detail ?? reason.ToString());

        private PlacementValidationResult(bool isValid, PlacementFailureReason reason, string conflictingPlacementId, string detail)
        {
            IsValid = isValid;
            Reason = reason;
            ConflictingPlacementId = conflictingPlacementId;
            Detail = detail;
        }
    }

    /// <summary>
    /// Stateless deterministic validator for all four placement modes:
    /// <see cref="HubPlacementKind.Slot"/>, <see cref="HubPlacementKind.Track"/>,
    /// <see cref="HubPlacementKind.Zone"/>, and <see cref="HubPlacementKind.AttachedSurface"/>.
    /// </summary>
    public static class HubPlacementValidator
    {
        /// <summary>
        /// Catalog-independent structural relation check shared by editing, validation, and formal persistence
        /// so malformed direct store writes (e.g. non-AttachedSurface with ParentPlacementId or empty TargetId)
        /// are rejected consistently.
        /// </summary>
        public static bool ValidateStructuralPlacement(DecorationPlacement placement, out string error)
        {
            error = null;
            if (placement == null || string.IsNullOrWhiteSpace(placement.PlacementId) || string.IsNullOrWhiteSpace(placement.DecorationId))
            {
                error = "Empty placement or decoration ID.";
                return false;
            }
            if (!HubPresentationSnapshotCodec.IsValidPlacementKind(placement.Kind))
            {
                error = $"Invalid placement kind {(byte)placement.Kind} on placement '{placement.PlacementId}'.";
                return false;
            }
            if (System.Text.Encoding.UTF8.GetByteCount(placement.PlacementId) > HubPresentationSnapshotCodec.MaxPlacementIdUtf8Bytes)
            {
                error = $"PlacementId '{placement.PlacementId}' exceeds MaxPlacementIdUtf8Bytes ({HubPresentationSnapshotCodec.MaxPlacementIdUtf8Bytes}).";
                return false;
            }
            if (placement.Kind != HubPlacementKind.AttachedSurface && string.IsNullOrWhiteSpace(placement.TargetId))
            {
                error = $"Non-AttachedSurface placement '{placement.PlacementId}' ({placement.Kind}) requires a non-empty TargetId.";
                return false;
            }
            if (placement.Kind != HubPlacementKind.AttachedSurface && !string.IsNullOrWhiteSpace(placement.ParentPlacementId))
            {
                error = $"Non-AttachedSurface placement '{placement.PlacementId}' ({placement.Kind}) must not specify ParentPlacementId.";
                return false;
            }
            if (placement.Kind == HubPlacementKind.AttachedSurface && string.IsNullOrWhiteSpace(placement.ParentPlacementId))
            {
                error = $"AttachedSurface placement '{placement.PlacementId}' requires a non-empty ParentPlacementId.";
                return false;
            }
            if (!placement.LocalPose.IsFinite)
            {
                error = $"Non-finite pose on placement '{placement.PlacementId}'.";
                return false;
            }
            if (placement.LocalPose.Scale.X <= 0.01f || placement.LocalPose.Scale.Y <= 0.01f || placement.LocalPose.Scale.Z <= 0.01f)
            {
                error = $"Placement '{placement.PlacementId}' scale components must be strictly positive (> 0.01).";
                return false;
            }
            return true;
        }

        public static PlacementValidationResult ValidatePlacement(
            HubRoomDescriptor roomDescriptor,
            HubLayoutDocument document,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            DecorationPlacement candidate,
            string ignorePlacementId = null,
            bool allowReplaceOccupiedSlot = false)
        {
            HashSet<string> ignoreSet = string.IsNullOrWhiteSpace(ignorePlacementId)
                ? null
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ignorePlacementId.Trim() };
            return ValidatePlacementInternal(roomDescriptor, document, catalog, ownership, candidate, ignoreSet, allowReplaceOccupiedSlot, isRevalidatingExistingPlacement: false);
        }

        public static PlacementValidationResult ValidatePlacementExcludingSet(
            HubRoomDescriptor roomDescriptor,
            HubLayoutDocument document,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            DecorationPlacement candidate,
            IReadOnlyCollection<string> ignorePlacementIds,
            bool allowReplaceOccupiedSlot = false) =>
            ValidatePlacementInternal(roomDescriptor, document, catalog, ownership, candidate, ignorePlacementIds, allowReplaceOccupiedSlot, isRevalidatingExistingPlacement: false);

        private static PlacementValidationResult ValidatePlacementInternal(
            HubRoomDescriptor roomDescriptor,
            HubLayoutDocument document,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            DecorationPlacement candidate,
            IReadOnlyCollection<string> ignorePlacementIds,
            bool allowReplaceOccupiedSlot,
            bool isRevalidatingExistingPlacement)
        {
            if (roomDescriptor == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom, "Room descriptor is null.");
            if (document == null || candidate == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, "Document or placement is null.");
            if (!HubPresentationSnapshotCodec.IsValidPlacementKind(candidate.Kind))
                return PlacementValidationResult.Fail(PlacementFailureReason.PlacementKindNotAllowed, $"Invalid placement kind {(byte)candidate.Kind}.");
            if (System.Text.Encoding.UTF8.GetByteCount(candidate.PlacementId) > HubPresentationSnapshotCodec.MaxPlacementIdUtf8Bytes)
                return PlacementValidationResult.Fail(PlacementFailureReason.DocumentLimitExceeded, $"PlacementId exceeds {HubPresentationSnapshotCodec.MaxPlacementIdUtf8Bytes} UTF-8 bytes.");
            if (candidate.Kind != HubPlacementKind.AttachedSurface && string.IsNullOrWhiteSpace(candidate.TargetId))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"TargetId is required for {candidate.Kind}.");
            if (candidate.Kind != HubPlacementKind.AttachedSurface && !string.IsNullOrWhiteSpace(candidate.ParentPlacementId))
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidTargetCombination, $"Non-AttachedSurface placement ({candidate.Kind}) cannot specify ParentPlacementId.");
            if (!candidate.LocalPose.IsFinite)
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, "Placement pose contains NaN or Infinity.");
            if (candidate.LocalPose.Scale.X <= 0.01f || candidate.LocalPose.Scale.Y <= 0.01f || candidate.LocalPose.Scale.Z <= 0.01f)
                return PlacementValidationResult.Fail(PlacementFailureReason.ScaleOutOfRange, "Placement scale components must be strictly positive (> 0.01).");
            if (catalog == null || !catalog.TryGet(candidate.DecorationId, out DecorationSpec spec))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownDecoration, $"Unknown decoration '{candidate.DecorationId}'.");

            if (!spec.SupportsVariant(candidate.VariantId))
                return PlacementValidationResult.Fail(PlacementFailureReason.VariantNotSupported, $"Variant '{candidate.VariantId}' is not supported by '{spec.DecorationId}'.");

            if (candidate.LocalPose.FlipX && !spec.AllowFlipX)
                return PlacementValidationResult.Fail(PlacementFailureReason.FlipNotAllowed, $"Decoration '{spec.DecorationId}' disallows FlipX.");

            HubPlacementMask requiredMask = HubDescriptorHelpers.ToMask(candidate.Kind);
            if ((spec.PlacementMask & requiredMask) == 0)
                return PlacementValidationResult.Fail(PlacementFailureReason.PlacementKindNotAllowed, $"Decoration '{spec.DecorationId}' cannot be placed as {candidate.Kind}.");

            document.TryGetRoom(roomDescriptor.RoomBindingId, out HubRoomLayout roomLayout);

            var effectiveIgnored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (ignorePlacementIds != null)
            {
                foreach (string id in ignorePlacementIds)
                {
                    if (!string.IsNullOrWhiteSpace(id))
                        effectiveIgnored.Add(id.Trim());
                }
            }

            // Reject duplicate PlacementId:
            // - For newly created placements, block colliding with active IDs, preserved IDs, AND preserved parent references
            //   so a new placement cannot hijack an absent DLC parent's ID.
            // - When re-validating an existing persisted placement inside ValidateDocument, allow preserved children (e.g.
            //   missing DLC cup) to legitimately reference this active parent's PlacementId without self-colliding!
            if (roomLayout != null && !effectiveIgnored.Contains(candidate.PlacementId))
            {
                bool idCollision = isRevalidatingExistingPlacement
                    ? roomLayout.ContainsPlacementId(candidate.PlacementId)
                    : roomLayout.ContainsOrReferencesPlacementId(candidate.PlacementId);
                if (idCollision)
                {
                    return PlacementValidationResult.Fail(
                        PlacementFailureReason.DuplicatePlacementId,
                        $"PlacementId '{candidate.PlacementId}' already exists or is referenced by preserved items in room '{roomDescriptor.RoomBindingId}'.",
                        candidate.PlacementId);
                }
            }

            // Identify an existing slot occupant (and all of its stacked descendants) that will be removed on slot replacement.
            if (allowReplaceOccupiedSlot && candidate.Kind == HubPlacementKind.Slot && roomLayout != null)
            {
                var occ = roomLayout.FindInSlot(candidate.TargetId);
                if (occ != null && !effectiveIgnored.Contains(occ.PlacementId))
                {
                    // Guard against promoting a stacked descendant into its own ancestor's slot (would cascade-delete the child!).
                    if (IsAncestorOf(roomLayout, occ.PlacementId, candidate.PlacementId))
                    {
                        return PlacementValidationResult.Fail(
                            PlacementFailureReason.InvalidTargetCombination,
                            $"Cannot move child '{candidate.PlacementId}' into ancestor '{occ.PlacementId}' slot '{candidate.TargetId}'.",
                            occ.PlacementId);
                    }

                    CollectSubtreeIds(roomLayout, occ.PlacementId, effectiveIgnored);
                }
            }

            // Ownership / stock accounting (accounting for full removal set)
            IDecorationOwnershipProvider stockProvider = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            DecorationStockInfo stock = stockProvider.GetStock(spec.DecorationId);
            if (!stock.IsUnlocked)
                return PlacementValidationResult.Fail(PlacementFailureReason.InsufficientStock, $"Decoration '{spec.DecorationId}' is locked.");

            int globalUsed = document.CountGlobalPlacementsExcludingSet(spec.DecorationId, effectiveIgnored);

            if (!stock.IsInfinite && globalUsed + 1 > stock.OwnedCount)
                return PlacementValidationResult.Fail(PlacementFailureReason.InsufficientStock, $"Owned={stock.OwnedCount}, already placed={globalUsed}.");

            if (spec.MaxGlobal > 0 && globalUsed + 1 > spec.MaxGlobal)
                return PlacementValidationResult.Fail(PlacementFailureReason.MaxGlobalExceeded, $"MaxGlobal={spec.MaxGlobal}.");

            // Room counts & complexity budget
            int roomSameDecoCount = 0;
            int roomTotalCount = 0;
            int roomComplexity = 0;

            if (roomLayout != null)
            {
                for (int i = 0; i < roomLayout.Placements.Count; i++)
                {
                    var p = roomLayout.Placements[i];
                    if (effectiveIgnored.Contains(p.PlacementId))
                        continue;

                    roomTotalCount++;
                    if (string.Equals(p.DecorationId, spec.DecorationId, StringComparison.OrdinalIgnoreCase))
                        roomSameDecoCount++;
                    if (catalog.TryGet(p.DecorationId, out DecorationSpec existingSpec))
                        roomComplexity += existingSpec.ComplexityCost;
                    else
                        roomComplexity += 1;
                }
            }

            if (spec.MaxPerRoom > 0 && roomSameDecoCount + 1 > spec.MaxPerRoom)
                return PlacementValidationResult.Fail(PlacementFailureReason.MaxPerRoomExceeded, $"MaxPerRoom={spec.MaxPerRoom}.");
            if (roomTotalCount + 1 > roomDescriptor.MaxPlacementCount)
                return PlacementValidationResult.Fail(PlacementFailureReason.MaxRoomPlacementsExceeded, $"Room max placements={roomDescriptor.MaxPlacementCount}.");
            if (roomComplexity + spec.ComplexityCost > roomDescriptor.MaxComplexityBudget)
                return PlacementValidationResult.Fail(PlacementFailureReason.ComplexityBudgetExceeded, $"Room budget={roomDescriptor.MaxComplexityBudget}, needed={roomComplexity + spec.ComplexityCost}.");

            // Spatial validation by placement kind
            PlacementValidationResult spatialResult = candidate.Kind switch
            {
                HubPlacementKind.Slot => ValidateSlot(roomDescriptor, roomLayout, spec, candidate, effectiveIgnored, allowReplaceOccupiedSlot),
                HubPlacementKind.Track => ValidateTrack(roomDescriptor, roomLayout, catalog, spec, candidate, effectiveIgnored),
                HubPlacementKind.Zone => ValidateZone(roomDescriptor, roomLayout, catalog, spec, candidate, effectiveIgnored),
                HubPlacementKind.AttachedSurface => ValidateAttachedSurface(roomDescriptor, roomLayout, catalog, spec, candidate, effectiveIgnored),
                _ => PlacementValidationResult.Fail(PlacementFailureReason.PlacementKindNotAllowed)
            };

            if (!spatialResult.IsValid)
                return spatialResult;

            // Cross-placement-kind spatial conflict group arbitration (e.g. Slot <-> Zone sharing physical floor area).
            if (candidate.Kind != HubPlacementKind.AttachedSurface && roomLayout != null)
            {
                var sharedCheck = ValidateSharedSpatialConflictGroup(roomDescriptor, roomLayout, catalog, spec, candidate, effectiveIgnored);
                if (!sharedCheck.IsValid)
                    return sharedCheck;
            }

            return PlacementValidationResult.Valid;
        }

        /// <summary>
        /// Validates all placements in a candidate document across all known room descriptors (stock, budgets, rules, and parent/child integrity).
        /// </summary>
        public static PlacementValidationResult ValidateDocument(
            HubLayoutDocument document,
            IReadOnlyDictionary<string, HubRoomDescriptor> roomsById,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership) =>
            ValidateDocument(document, roomsById, catalog, ownership, baselineForUnregisteredRooms: null);

        public static PlacementValidationResult ValidateDocument(
            HubLayoutDocument document,
            IReadOnlyDictionary<string, HubRoomDescriptor> roomsById,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            HubLayoutDocument baselineForUnregisteredRooms)
        {
            if (document == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, "Document is null.");
            if (!HubPresentationSnapshotCodec.IsValidOverlayMode(document.FestivalOverlayMode))
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, $"Invalid overlay mode {(byte)document.FestivalOverlayMode}.");
            if (catalog == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownDecoration, "Catalog is null.");

            IDecorationOwnershipProvider stockProvider = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            var globalCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var kv in document.Rooms)
            {
                var roomLayout = kv.Value;
                if (roomLayout == null) continue;
                var seenRoomIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < roomLayout.Placements.Count; i++)
                {
                    var p = roomLayout.Placements[i];
                    if (!HubPresentationSnapshotCodec.IsValidPlacementKind(p.Kind))
                        return PlacementValidationResult.Fail(PlacementFailureReason.PlacementKindNotAllowed, $"Placement '{p.PlacementId}' has invalid kind {(byte)p.Kind}.", p.PlacementId);
                    if (System.Text.Encoding.UTF8.GetByteCount(p.PlacementId) > HubPresentationSnapshotCodec.MaxPlacementIdUtf8Bytes)
                        return PlacementValidationResult.Fail(PlacementFailureReason.DocumentLimitExceeded, $"PlacementId '{p.PlacementId}' exceeds max length.", p.PlacementId);
                    if (!seenRoomIds.Add(p.PlacementId))
                        return PlacementValidationResult.Fail(PlacementFailureReason.DuplicatePlacementId, $"Duplicate PlacementId '{p.PlacementId}'.", p.PlacementId);
                    if (p.Kind != HubPlacementKind.AttachedSurface && string.IsNullOrWhiteSpace(p.TargetId))
                        return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Placement '{p.PlacementId}' requires a TargetId.", p.PlacementId);
                    if (p.Kind != HubPlacementKind.AttachedSurface && !string.IsNullOrWhiteSpace(p.ParentPlacementId))
                        return PlacementValidationResult.Fail(PlacementFailureReason.InvalidTargetCombination, $"Non-AttachedSurface placement '{p.PlacementId}' cannot have ParentPlacementId.", p.PlacementId);
                    if (!p.LocalPose.IsFinite)
                        return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, $"Placement '{p.PlacementId}' has non-finite pose.", p.PlacementId);
                    if (!catalog.TryGet(p.DecorationId, out DecorationSpec spec))
                        return PlacementValidationResult.Fail(PlacementFailureReason.UnknownDecoration, $"Unknown decoration '{p.DecorationId}'.", p.PlacementId);

                    DecorationStockInfo stock = stockProvider.GetStock(spec.DecorationId);
                    if (!stock.IsUnlocked)
                        return PlacementValidationResult.Fail(PlacementFailureReason.InsufficientStock, $"Decoration '{spec.DecorationId}' is locked.", p.PlacementId);

                    globalCounts.TryGetValue(spec.DecorationId, out int used);
                    used++;
                    globalCounts[spec.DecorationId] = used;
                    if (!stock.IsInfinite && used > stock.OwnedCount)
                        return PlacementValidationResult.Fail(PlacementFailureReason.InsufficientStock, $"Owned={stock.OwnedCount}, required={used} for '{spec.DecorationId}'.", p.PlacementId);
                    if (spec.MaxGlobal > 0 && used > spec.MaxGlobal)
                        return PlacementValidationResult.Fail(PlacementFailureReason.MaxGlobalExceeded, $"MaxGlobal={spec.MaxGlobal} exceeded for '{spec.DecorationId}'.", p.PlacementId);
                }
            }

            if (roomsById == null)
                return PlacementValidationResult.Valid;

            foreach (var kv in document.Rooms)
            {
                var roomLayout = kv.Value;
                if (roomLayout == null)
                    continue;
                if (!roomsById.TryGetValue(roomLayout.RoomBindingId, out HubRoomDescriptor roomDesc))
                {
                    // Allow untouched historical rooms to survive unchanged across single-room edits,
                    // but strictly forbid modifying or replacing an unregistered room without its descriptor.
                    if (baselineForUnregisteredRooms != null &&
                        !AreRoomLayoutsIdentical(baselineForUnregisteredRooms, roomLayout))
                    {
                        return PlacementValidationResult.Fail(
                            PlacementFailureReason.UnknownRoom,
                            $"Cannot modify or apply preset to unregistered room '{roomLayout.RoomBindingId}' without its HubRoomDescriptor.");
                    }
                    continue;
                }

                // Validate each placement against a progressively constructed room copy (topological order)
                var ordered = OrderTopologically(roomLayout.Placements);
                var sandbox = document.Clone();
                sandbox.Rooms[roomDesc.RoomBindingId] = new HubRoomLayout(roomDesc.RoomBindingId, roomLayout.BaseThemeId);
                for (int i = 0; i < roomLayout.PreservedUnknownPlacements.Count; i++)
                    sandbox.Rooms[roomDesc.RoomBindingId].PreservedUnknownPlacements.Add(roomLayout.PreservedUnknownPlacements[i].Clone());

                for (int i = 0; i < ordered.Count; i++)
                {
                    var p = ordered[i];
                    var res = ValidatePlacementInternal(roomDesc, sandbox, catalog, ownership, p, null, allowReplaceOccupiedSlot: false, isRevalidatingExistingPlacement: true);
                    if (!res.IsValid)
                        return res;
                    sandbox.Rooms[roomDesc.RoomBindingId].Placements.Add(p.Clone());
                }
            }

            // Also inspect baseline rooms omitted from document.Rooms: deleting an unregistered room without
            // its HubRoomDescriptor (e.g. via a preset that omitted that room) must never pass silently.
            if (baselineForUnregisteredRooms != null)
            {
                foreach (var kv in baselineForUnregisteredRooms.Rooms)
                {
                    var baseRoom = kv.Value;
                    if (baseRoom == null)
                        continue;
                    if (roomsById.ContainsKey(baseRoom.RoomBindingId))
                        continue;
                    if (!document.Rooms.ContainsKey(baseRoom.RoomBindingId))
                    {
                        return PlacementValidationResult.Fail(
                            PlacementFailureReason.UnknownRoom,
                            $"Cannot delete unregistered room '{baseRoom.RoomBindingId}' without its HubRoomDescriptor.");
                    }
                }
            }

            return PlacementValidationResult.Valid;
        }

        internal static void CollectSubtreeIds(HubRoomLayout room, string rootId, HashSet<string> target)
        {
            if (room == null || string.IsNullOrWhiteSpace(rootId) || target == null)
                return;
            target.Add(rootId.Trim());
            bool added;
            do
            {
                added = false;
                for (int i = 0; i < room.Placements.Count; i++)
                {
                    var p = room.Placements[i];
                    if (!string.IsNullOrEmpty(p.ParentPlacementId) &&
                        target.Contains(p.ParentPlacementId) &&
                        target.Add(p.PlacementId))
                    {
                        added = true;
                    }
                }
            } while (added);
        }

        internal static bool IsAncestorOf(HubRoomLayout room, string potentialAncestorId, string placementId)
        {
            if (room == null || string.IsNullOrWhiteSpace(potentialAncestorId) || string.IsNullOrWhiteSpace(placementId))
                return false;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DecorationPlacement cursor = room.FindByPlacementId(placementId);
            while (cursor != null && !string.IsNullOrEmpty(cursor.ParentPlacementId))
            {
                if (!visited.Add(cursor.PlacementId))
                    return false;
                if (string.Equals(cursor.ParentPlacementId, potentialAncestorId, StringComparison.OrdinalIgnoreCase))
                    return true;
                cursor = room.FindByPlacementId(cursor.ParentPlacementId);
            }
            return false;
        }

        private static List<DecorationPlacement> OrderTopologically(IReadOnlyList<DecorationPlacement> placements)
        {
            var result = new List<DecorationPlacement>(placements.Count);
            var remaining = new List<DecorationPlacement>(placements);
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
            for (int i = 0; i < remaining.Count; i++)
                result.Add(remaining[i]);
            return result;
        }

        private static PlacementValidationResult ValidateSlot(
            HubRoomDescriptor room,
            HubRoomLayout layout,
            DecorationSpec spec,
            DecorationPlacement candidate,
            HashSet<string> ignoredIds,
            bool allowReplaceOccupiedSlot)
        {
            if (!room.TryGetSlot(candidate.TargetId, out HubSlotDescriptor slot))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Unknown slot '{candidate.TargetId}'.");

            if (!slot.IsPlayerEditable)
                return PlacementValidationResult.Fail(PlacementFailureReason.PlacementKindNotAllowed, $"Slot '{slot.SlotId}' is reserved and not player-editable.");

            if (!HubDescriptorHelpers.AnyTagMatches(slot.AllowedTags, spec.Tags))
                return PlacementValidationResult.Fail(PlacementFailureReason.TagMismatch, $"Decoration '{spec.DecorationId}' tags do not match slot '{slot.SlotId}'.");

            if (candidate.LocalPose.FlipX && !slot.AllowFlipX)
                return PlacementValidationResult.Fail(PlacementFailureReason.FlipNotAllowed, $"Slot '{slot.SlotId}' disallows FlipX.");

            var rotCheck = ValidateRotation(candidate.LocalPose.EulerAngles, slot.RotationMode);
            if (!rotCheck.IsValid)
                return rotCheck;

            if (!IsScaleWithin(candidate.LocalPose.Scale, slot.ScaleMin, slot.ScaleMax))
                return PlacementValidationResult.Fail(PlacementFailureReason.ScaleOutOfRange, $"Scale outside [{slot.ScaleMin:F2}, {slot.ScaleMax:F2}].");

            var offsetBounds = new HubBounds3(slot.OffsetMin, slot.OffsetMax);
            if (!offsetBounds.ContainsPoint(candidate.LocalPose.Position))
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Slot offset {candidate.LocalPose.Position} exceeds allowed slot range.");

            if (layout != null)
            {
                for (int i = 0; i < layout.Placements.Count; i++)
                {
                    var p = layout.Placements[i];
                    if (ignoredIds.Contains(p.PlacementId))
                        continue;

                    if (p.Kind != HubPlacementKind.Slot)
                        continue;

                    if (string.Equals(p.TargetId, slot.SlotId, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!allowReplaceOccupiedSlot)
                            return PlacementValidationResult.Fail(PlacementFailureReason.SlotOccupied, $"Slot '{slot.SlotId}' is already occupied.", p.PlacementId);
                        continue;
                    }

                    if (!string.IsNullOrEmpty(slot.ExclusiveGroup) &&
                        room.TryGetSlot(p.TargetId, out HubSlotDescriptor otherSlot) &&
                        string.Equals(otherSlot.ExclusiveGroup, slot.ExclusiveGroup, StringComparison.OrdinalIgnoreCase))
                    {
                        return PlacementValidationResult.Fail(
                            PlacementFailureReason.ExclusiveGroupConflict,
                            $"Exclusive group '{slot.ExclusiveGroup}' already occupied by slot '{otherSlot.SlotId}'.",
                            p.PlacementId);
                    }
                }
            }

            return PlacementValidationResult.Valid;
        }

        private static PlacementValidationResult ValidateTrack(
            HubRoomDescriptor room,
            HubRoomLayout layout,
            HubDecorationCatalog catalog,
            DecorationSpec spec,
            DecorationPlacement candidate,
            HashSet<string> ignoredIds)
        {
            if (!room.TryGetTrack(candidate.TargetId, out HubTrackDescriptor track))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Unknown track '{candidate.TargetId}'.");

            if (!HubDescriptorHelpers.AnyTagMatches(track.AllowedTags, spec.Tags))
                return PlacementValidationResult.Fail(PlacementFailureReason.TagMismatch, $"Decoration '{spec.DecorationId}' tags do not match track '{track.TrackId}'.");

            if (candidate.LocalPose.FlipX && !track.AllowFlipX)
                return PlacementValidationResult.Fail(PlacementFailureReason.FlipNotAllowed, $"Track '{track.TrackId}' disallows FlipX.");

            var rotCheck = ValidateRotation(candidate.LocalPose.EulerAngles, track.RotationMode);
            if (!rotCheck.IsValid)
                return rotCheck;

            track.ProjectDistance(candidate.LocalPose.Position, out float perpDist);
            if (perpDist > 0.15f)
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Placement is {perpDist:F2} units off track '{track.TrackId}'.");

            track.ComputeProjectedInterval(candidate.LocalPose, spec.FootprintSize, spec.ClearanceMargin, out float candMin, out float candMax);
            if (candMin < -0.01f || candMax > track.Length + 0.01f)
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Track footprint [{candMin:F2}, {candMax:F2}] exceeds track length {track.Length:F2}.");

            if (layout != null)
            {
                for (int i = 0; i < layout.Placements.Count; i++)
                {
                    var p = layout.Placements[i];
                    if (ignoredIds.Contains(p.PlacementId))
                        continue;
                    if (p.Kind != HubPlacementKind.Track || !string.Equals(p.TargetId, track.TrackId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    HubVec3 otherSize = catalog.TryGet(p.DecorationId, out DecorationSpec otherSpec) ? otherSpec.FootprintSize : HubVec3.One;
                    float otherMargin = otherSpec != null ? otherSpec.ClearanceMargin : 0f;
                    track.ComputeProjectedInterval(p.LocalPose, otherSize, otherMargin, out float otherMin, out float otherMax);
                    if (candMin < otherMax - 0.001f && candMax > otherMin + 0.001f)
                        return PlacementValidationResult.Fail(PlacementFailureReason.FootprintCollision, $"Overlaps track placement '{p.PlacementId}'.", p.PlacementId);
                }
            }

            return PlacementValidationResult.Valid;
        }

        private static PlacementValidationResult ValidateZone(
            HubRoomDescriptor room,
            HubRoomLayout layout,
            HubDecorationCatalog catalog,
            DecorationSpec spec,
            DecorationPlacement candidate,
            HashSet<string> ignoredIds)
        {
            if (!room.TryGetZone(candidate.TargetId, out HubZoneDescriptor zone))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Unknown zone '{candidate.TargetId}'.");

            if (!HubDescriptorHelpers.AnyTagMatches(zone.AllowedTags, spec.Tags))
                return PlacementValidationResult.Fail(PlacementFailureReason.TagMismatch, $"Decoration '{spec.DecorationId}' tags do not match zone '{zone.ZoneId}'.");

            if (candidate.LocalPose.FlipX && !zone.AllowFlipX)
                return PlacementValidationResult.Fail(PlacementFailureReason.FlipNotAllowed, $"Zone '{zone.ZoneId}' disallows FlipX.");

            var rotCheck = ValidateRotation(candidate.LocalPose.EulerAngles, zone.RotationMode);
            if (!rotCheck.IsValid)
                return rotCheck;

            // Enforce planar normal tolerance even when GridCellSize == 0 (free placement).
            const float normalEps = 0.05f;
            switch (zone.Orientation)
            {
                case HubZoneOrientation.FloorXZ:
                    if (Math.Abs(candidate.LocalPose.Position.Y - zone.Bounds.Min.Y) > normalEps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"FloorXZ placement Y={candidate.LocalPose.Position.Y:F2} deviates from plane Y={zone.Bounds.Min.Y:F2}.");
                    break;
                case HubZoneOrientation.WallXY:
                    if (Math.Abs(candidate.LocalPose.Position.Z - zone.Bounds.Min.Z) > normalEps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"WallXY placement Z={candidate.LocalPose.Position.Z:F2} deviates from plane Z={zone.Bounds.Min.Z:F2}.");
                    break;
                case HubZoneOrientation.WallZY:
                    if (Math.Abs(candidate.LocalPose.Position.X - zone.Bounds.Min.X) > normalEps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"WallZY placement X={candidate.LocalPose.Position.X:F2} deviates from plane X={zone.Bounds.Min.X:F2}.");
                    break;
            }

            HubBounds3 candBox = HubBounds3.ComputeFootprint(candidate.LocalPose, spec.FootprintSize, zone.Orientation, spec.ClearanceMargin);
            if (!IsFootprintInsideZone(zone, candBox))
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Placement footprint escapes zone '{zone.ZoneId}'.");

            if (layout != null)
            {
                for (int i = 0; i < layout.Placements.Count; i++)
                {
                    var p = layout.Placements[i];
                    if (ignoredIds.Contains(p.PlacementId))
                        continue;
                    if (p.Kind != HubPlacementKind.Zone || !string.Equals(p.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    HubVec3 otherSize = catalog.TryGet(p.DecorationId, out DecorationSpec otherSpec) ? otherSpec.FootprintSize : HubVec3.One;
                    float otherMargin = otherSpec != null ? otherSpec.ClearanceMargin : 0f;
                    HubBounds3 otherBox = HubBounds3.ComputeFootprint(p.LocalPose, otherSize, zone.Orientation, otherMargin);
                    if (candBox.Intersects(otherBox))
                        return PlacementValidationResult.Fail(PlacementFailureReason.FootprintCollision, $"Overlaps zone placement '{p.PlacementId}'.", p.PlacementId);
                }
            }

            return PlacementValidationResult.Valid;
        }

        private static PlacementValidationResult ValidateAttachedSurface(
            HubRoomDescriptor room,
            HubRoomLayout layout,
            HubDecorationCatalog catalog,
            DecorationSpec spec,
            DecorationPlacement candidate,
            HashSet<string> ignoredIds)
        {
            if (layout == null || string.IsNullOrWhiteSpace(candidate.ParentPlacementId))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentNotFound, "ParentPlacementId is required for AttachedSurface placement.");

            if (string.Equals(candidate.PlacementId, candidate.ParentPlacementId, StringComparison.OrdinalIgnoreCase))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentCycleDetected, "Placement cannot parent itself.");

            if (ignoredIds.Contains(candidate.ParentPlacementId))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentNotFound, $"Parent placement '{candidate.ParentPlacementId}' is being removed.");

            DecorationPlacement parent = layout.FindByPlacementId(candidate.ParentPlacementId);
            if (parent == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentNotFound, $"Parent placement '{candidate.ParentPlacementId}' not found.");

            // Check cycle up the ancestor chain
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { candidate.PlacementId };
            DecorationPlacement cursor = parent;
            while (cursor != null)
            {
                if (!visited.Add(cursor.PlacementId))
                    return PlacementValidationResult.Fail(PlacementFailureReason.ParentCycleDetected, "Parent chain contains a cycle.");
                cursor = string.IsNullOrEmpty(cursor.ParentPlacementId) ? null : layout.FindByPlacementId(cursor.ParentPlacementId);
            }

            if (parent.Kind == HubPlacementKind.Zone && room.TryGetZone(parent.TargetId, out HubZoneDescriptor parentZone) && !parentZone.AllowStacking)
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentProvidesNoSurface, $"Zone '{parentZone.ZoneId}' disallows surface stacking.");

            if (!catalog.TryGet(parent.DecorationId, out DecorationSpec parentSpec) || !parentSpec.ProvidesSurface)
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentProvidesNoSurface, $"Parent '{parent.DecorationId}' does not provide a stackable surface.");

            if (spec.RequiredSurfaceTags.Count > 0 && !HubDescriptorHelpers.ContainsTag(spec.RequiredSurfaceTags, parentSpec.ProvidedSurfaceTag))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentSurfaceTagMismatch, $"Surface '{parentSpec.ProvidedSurfaceTag}' does not match required tags of '{spec.DecorationId}'.");

            // Child pose is expressed in parent surface local space (centered on surface, resting on Y=0).
            // Only apply default 0.5f fallback when SurfaceBoundsSize.Y is unset/non-positive; strictly enforce any positive height.
            float surfaceMaxY = parentSpec.SurfaceBoundsSize.Y > 0.001f ? parentSpec.SurfaceBoundsSize.Y : 0.5f;
            HubBounds3 surfaceLocalBounds = HubBounds3.FromCenterAndSize(
                new HubVec3(0f, surfaceMaxY * 0.5f, 0f),
                new HubVec3(parentSpec.SurfaceBoundsSize.X, surfaceMaxY, parentSpec.SurfaceBoundsSize.Z));
            HubBounds3 childBox = HubBounds3.ComputeFootprint(candidate.LocalPose, spec.FootprintSize, HubZoneOrientation.FloorXZ, spec.ClearanceMargin);

            // Enforce XZ surface bounds AND full rotated bounding box Y interval [0, surfaceMaxY]
            // (so inverted/pitched children cannot penetrate below the tabletop into negative Y).
            if (candidate.LocalPose.Position.Y < -0.05f ||
                candidate.LocalPose.Position.Y > 0.05f ||
                childBox.Min.X < surfaceLocalBounds.Min.X - 0.01f || childBox.Max.X > surfaceLocalBounds.Max.X + 0.01f ||
                childBox.Min.Z < surfaceLocalBounds.Min.Z - 0.01f || childBox.Max.Z > surfaceLocalBounds.Max.Z + 0.01f ||
                childBox.Min.Y < -0.05f ||
                childBox.Max.Y > surfaceMaxY + 0.05f)
            {
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Child exceeds parent surface bounds on '{parent.PlacementId}'.");
            }

            // Sibling collision on the same parent
            for (int i = 0; i < layout.Placements.Count; i++)
            {
                var p = layout.Placements[i];
                if (ignoredIds.Contains(p.PlacementId))
                    continue;
                if (p.Kind != HubPlacementKind.AttachedSurface ||
                    !string.Equals(p.ParentPlacementId, parent.PlacementId, StringComparison.OrdinalIgnoreCase))
                    continue;

                HubVec3 otherSize = catalog.TryGet(p.DecorationId, out DecorationSpec otherSpec) ? otherSpec.FootprintSize : HubVec3.One;
                float otherMargin = otherSpec != null ? otherSpec.ClearanceMargin : 0f;
                HubBounds3 otherBox = HubBounds3.ComputeFootprint(p.LocalPose, otherSize, HubZoneOrientation.FloorXZ, otherMargin);
                if (childBox.Intersects(otherBox))
                    return PlacementValidationResult.Fail(PlacementFailureReason.FootprintCollision, $"Overlaps sibling '{p.PlacementId}' on parent surface.", p.PlacementId);
            }

            return PlacementValidationResult.Valid;
        }

        private static PlacementValidationResult ValidateSharedSpatialConflictGroup(
            HubRoomDescriptor room,
            HubRoomLayout layout,
            HubDecorationCatalog catalog,
            DecorationSpec spec,
            DecorationPlacement candidate,
            HashSet<string> ignoredIds)
        {
            if (!TryGetRoomLocalFootprintAndConflictGroup(room, candidate, spec, out HubBounds3 candBox, out string candGroup) ||
                string.IsNullOrEmpty(candGroup))
            {
                return PlacementValidationResult.Valid;
            }

            for (int i = 0; i < layout.Placements.Count; i++)
            {
                var other = layout.Placements[i];
                if (ignoredIds.Contains(other.PlacementId) || other.Kind == HubPlacementKind.AttachedSurface)
                    continue;
                // Same-target same-kind collisions were already handled by ValidateSlot/ValidateTrack/ValidateZone.
                if (other.Kind == candidate.Kind && string.Equals(other.TargetId, candidate.TargetId, StringComparison.OrdinalIgnoreCase))
                    continue;

                catalog.TryGet(other.DecorationId, out DecorationSpec otherSpec);
                if (!TryGetRoomLocalFootprintAndConflictGroup(room, other, otherSpec, out HubBounds3 otherBox, out string otherGroup) ||
                    !string.Equals(candGroup, otherGroup, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (candBox.Intersects(otherBox))
                {
                    return PlacementValidationResult.Fail(
                        PlacementFailureReason.FootprintCollision,
                        $"Overlaps placement '{other.PlacementId}' in shared spatial conflict group '{candGroup}'.",
                        other.PlacementId);
                }
            }

            return PlacementValidationResult.Valid;
        }

        internal static bool TryGetRoomLocalFootprintAndConflictGroup(
            HubRoomDescriptor room,
            DecorationPlacement placement,
            DecorationSpec spec,
            out HubBounds3 box,
            out string conflictGroup)
        {
            box = default;
            conflictGroup = string.Empty;
            if (room == null || placement == null)
                return false;

            HubVec3 size = spec != null ? spec.FootprintSize : HubVec3.One;
            float margin = spec != null ? spec.ClearanceMargin : 0f;

            switch (placement.Kind)
            {
                case HubPlacementKind.Slot:
                    if (!room.TryGetSlot(placement.TargetId, out HubSlotDescriptor slot))
                        return false;
                    conflictGroup = slot.SpatialConflictGroup;
                    box = slot.ComputeRoomLocalFootprint(
                        placement.LocalPose,
                        size,
                        margin,
                        HubZoneOrientation.FloorXZ);
                    return true;

                case HubPlacementKind.Track:
                    if (!room.TryGetTrack(placement.TargetId, out HubTrackDescriptor track))
                        return false;
                    conflictGroup = track.SpatialConflictGroup;
                    box = HubBounds3.ComputeFootprint(placement.LocalPose, size, HubZoneOrientation.FloorXZ, margin);
                    return true;

                case HubPlacementKind.Zone:
                    if (!room.TryGetZone(placement.TargetId, out HubZoneDescriptor zone))
                        return false;
                    conflictGroup = zone.SpatialConflictGroup;
                    box = HubBounds3.ComputeFootprint(placement.LocalPose, size, zone.Orientation, margin);
                    return true;

                default:
                    return false;
            }
        }

        private static bool IsFootprintInsideZone(HubZoneDescriptor zone, HubBounds3 box)
        {
            const float eps = 0.01f;
            return zone.Orientation switch
            {
                HubZoneOrientation.FloorXZ =>
                    box.Min.X >= zone.Bounds.Min.X - eps && box.Max.X <= zone.Bounds.Max.X + eps &&
                    box.Min.Z >= zone.Bounds.Min.Z - eps && box.Max.Z <= zone.Bounds.Max.Z + eps,
                HubZoneOrientation.WallXY =>
                    box.Min.X >= zone.Bounds.Min.X - eps && box.Max.X <= zone.Bounds.Max.X + eps &&
                    box.Min.Y >= zone.Bounds.Min.Y - eps && box.Max.Y <= zone.Bounds.Max.Y + eps,
                HubZoneOrientation.WallZY =>
                    box.Min.Z >= zone.Bounds.Min.Z - eps && box.Max.Z <= zone.Bounds.Max.Z + eps &&
                    box.Min.Y >= zone.Bounds.Min.Y - eps && box.Max.Y <= zone.Bounds.Max.Y + eps,
                _ => zone.Bounds.ContainsBox(box, eps)
            };
        }

        private static PlacementValidationResult ValidateRotation(HubVec3 euler, HubRotationMode mode)
        {
            const float eps = 0.5f;
            switch (mode)
            {
                case HubRotationMode.Locked:
                    if (Math.Abs(NormalizeAngle(euler.X)) > eps ||
                        Math.Abs(NormalizeAngle(euler.Y)) > eps ||
                        Math.Abs(NormalizeAngle(euler.Z)) > eps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Rotation is locked.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.Step90Yaw:
                    if (Math.Abs(NormalizeAngle(euler.X)) > eps || Math.Abs(NormalizeAngle(euler.Z)) > eps || !IsMultipleOf(euler.Y, 90f, eps))
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only 90-degree yaw steps are allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.Step45Yaw:
                    if (Math.Abs(NormalizeAngle(euler.X)) > eps || Math.Abs(NormalizeAngle(euler.Z)) > eps || !IsMultipleOf(euler.Y, 45f, eps))
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only 45-degree yaw steps are allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.FreeYaw:
                    if (Math.Abs(NormalizeAngle(euler.X)) > eps || Math.Abs(NormalizeAngle(euler.Z)) > eps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only yaw rotation is allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.Step90RollZ:
                    if (Math.Abs(NormalizeAngle(euler.X)) > eps || Math.Abs(NormalizeAngle(euler.Y)) > eps || !IsMultipleOf(euler.Z, 90f, eps))
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only 90-degree Z-roll steps are allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.FreeRollZ:
                    if (Math.Abs(NormalizeAngle(euler.X)) > eps || Math.Abs(NormalizeAngle(euler.Y)) > eps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only Z-roll rotation is allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.Step90RollX:
                    if (Math.Abs(NormalizeAngle(euler.Y)) > eps || Math.Abs(NormalizeAngle(euler.Z)) > eps || !IsMultipleOf(euler.X, 90f, eps))
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only 90-degree X-roll steps are allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.FreeRollX:
                    if (Math.Abs(NormalizeAngle(euler.Y)) > eps || Math.Abs(NormalizeAngle(euler.Z)) > eps)
                        return PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed, "Only X-roll rotation is allowed.");
                    return PlacementValidationResult.Valid;

                case HubRotationMode.Free3D:
                default:
                    return PlacementValidationResult.Valid;
            }
        }

        private static bool IsScaleWithin(HubVec3 scale, float min, float max)
        {
            const float eps = 0.001f;
            return scale.X >= min - eps && scale.X <= max + eps &&
                   scale.Y >= min - eps && scale.Y <= max + eps &&
                   scale.Z >= min - eps && scale.Z <= max + eps;
        }

        private static float NormalizeAngle(float degrees)
        {
            float m = degrees % 360f;
            if (m > 180f) m -= 360f;
            if (m < -180f) m += 360f;
            return m;
        }

        private static bool IsMultipleOf(float degrees, float step, float eps)
        {
            float mod = Math.Abs(degrees % step);
            return mod <= eps || Math.Abs(step - mod) <= eps;
        }

        private static bool IsIgnored(string placementId, string ignorePlacementId) =>
            !string.IsNullOrEmpty(ignorePlacementId) &&
            string.Equals(placementId, ignorePlacementId, StringComparison.OrdinalIgnoreCase);

        private static bool AreRoomLayoutsIdentical(HubLayoutDocument baselineDoc, HubRoomLayout candidateRoom)
        {
            if (baselineDoc == null || candidateRoom == null)
                return false;
            if (!baselineDoc.TryGetRoom(candidateRoom.RoomBindingId, out HubRoomLayout baseRoom) || baseRoom == null)
                return candidateRoom.Placements.Count == 0 && candidateRoom.PreservedUnknownPlacements.Count == 0;
            if (!string.Equals(baseRoom.BaseThemeId, candidateRoom.BaseThemeId, StringComparison.Ordinal))
                return false;
            return ArePlacementListsIdentical(baseRoom.Placements, candidateRoom.Placements) &&
                   ArePlacementListsIdentical(baseRoom.PreservedUnknownPlacements, candidateRoom.PreservedUnknownPlacements);
        }

        private static bool ArePlacementListsIdentical(List<DecorationPlacement> a, List<DecorationPlacement> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i];
                var y = b[i];
                if (!string.Equals(x.PlacementId, y.PlacementId, StringComparison.OrdinalIgnoreCase) ||
                    x.Kind != y.Kind ||
                    !string.Equals(x.TargetId, y.TargetId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(x.ParentPlacementId, y.ParentPlacementId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(x.DecorationId, y.DecorationId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(x.VariantId, y.VariantId, StringComparison.OrdinalIgnoreCase) ||
                    !x.LocalPose.ApproxEquals(y.LocalPose))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
