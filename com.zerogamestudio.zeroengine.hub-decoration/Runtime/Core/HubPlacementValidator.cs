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
        PresetNotFound = 27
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
        public static PlacementValidationResult ValidatePlacement(
            HubRoomDescriptor roomDescriptor,
            HubLayoutDocument document,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            DecorationPlacement candidate,
            string ignorePlacementId = null,
            bool allowReplaceOccupiedSlot = false)
        {
            if (roomDescriptor == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom, "Room descriptor is null.");
            if (document == null || candidate == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, "Document or placement is null.");
            if (!candidate.LocalPose.IsFinite)
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidPose, "Placement pose contains NaN or Infinity.");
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

            // Identify an existing occupant that will be replaced (for slot replacement accounting).
            DecorationPlacement replacedSlotOccupant = null;
            if (allowReplaceOccupiedSlot && candidate.Kind == HubPlacementKind.Slot && roomLayout != null)
            {
                var occ = roomLayout.FindInSlot(candidate.TargetId);
                if (occ != null && !IsIgnored(occ.PlacementId, ignorePlacementId))
                    replacedSlotOccupant = occ;
            }

            // Ownership / stock accounting
            IDecorationOwnershipProvider stockProvider = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            DecorationStockInfo stock = stockProvider.GetStock(spec.DecorationId);
            if (!stock.IsUnlocked)
                return PlacementValidationResult.Fail(PlacementFailureReason.InsufficientStock, $"Decoration '{spec.DecorationId}' is locked.");

            int globalUsed = document.CountGlobalPlacements(spec.DecorationId, ignorePlacementId);
            if (replacedSlotOccupant != null &&
                string.Equals(replacedSlotOccupant.DecorationId, spec.DecorationId, StringComparison.OrdinalIgnoreCase))
            {
                globalUsed = Math.Max(0, globalUsed - 1);
            }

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
                    if (IsIgnored(p.PlacementId, ignorePlacementId))
                        continue;
                    if (replacedSlotOccupant != null && string.Equals(p.PlacementId, replacedSlotOccupant.PlacementId, StringComparison.OrdinalIgnoreCase))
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
            switch (candidate.Kind)
            {
                case HubPlacementKind.Slot:
                    return ValidateSlot(roomDescriptor, roomLayout, spec, candidate, ignorePlacementId, allowReplaceOccupiedSlot);

                case HubPlacementKind.Track:
                    return ValidateTrack(roomDescriptor, roomLayout, catalog, spec, candidate, ignorePlacementId);

                case HubPlacementKind.Zone:
                    return ValidateZone(roomDescriptor, roomLayout, catalog, spec, candidate, ignorePlacementId);

                case HubPlacementKind.AttachedSurface:
                    return ValidateAttachedSurface(roomDescriptor, roomLayout, catalog, spec, candidate, ignorePlacementId);

                default:
                    return PlacementValidationResult.Fail(PlacementFailureReason.PlacementKindNotAllowed);
            }
        }

        private static PlacementValidationResult ValidateSlot(
            HubRoomDescriptor room,
            HubRoomLayout layout,
            DecorationSpec spec,
            DecorationPlacement candidate,
            string ignorePlacementId,
            bool allowReplaceOccupiedSlot)
        {
            if (!room.TryGetSlot(candidate.TargetId, out HubSlotDescriptor slot))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Unknown slot '{candidate.TargetId}'.");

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
                    if (IsIgnored(p.PlacementId, ignorePlacementId))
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
            string ignorePlacementId)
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

            float dist = track.ProjectDistance(candidate.LocalPose.Position, out float perpDist);
            if (perpDist > 0.15f)
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Placement is {perpDist:F2} units off track '{track.TrackId}'.");

            float candHalf = Math.Max(0.05f, Math.Abs(spec.FootprintSize.X * candidate.LocalPose.Scale.X) * 0.5f + spec.ClearanceMargin);
            float candMin = dist - candHalf;
            float candMax = dist + candHalf;
            if (candMin < -0.01f || candMax > track.Length + 0.01f)
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Track footprint [{candMin:F2}, {candMax:F2}] exceeds track length {track.Length:F2}.");

            if (layout != null)
            {
                for (int i = 0; i < layout.Placements.Count; i++)
                {
                    var p = layout.Placements[i];
                    if (IsIgnored(p.PlacementId, ignorePlacementId))
                        continue;
                    if (p.Kind != HubPlacementKind.Track || !string.Equals(p.TargetId, track.TrackId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    float otherDist = track.ProjectDistance(p.LocalPose.Position, out _);
                    float otherHalf = catalog.TryGet(p.DecorationId, out DecorationSpec otherSpec)
                        ? Math.Max(0.05f, Math.Abs(otherSpec.FootprintSize.X * p.LocalPose.Scale.X) * 0.5f + otherSpec.ClearanceMargin)
                        : 0.5f;
                    if (candMin < otherDist + otherHalf - 0.001f && candMax > otherDist - otherHalf + 0.001f)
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
            string ignorePlacementId)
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

            HubBounds3 candBox = HubBounds3.ComputeFootprint(candidate.LocalPose, spec.FootprintSize, zone.Orientation, spec.ClearanceMargin);
            if (!IsFootprintInsideZone(zone, candBox))
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Placement footprint escapes zone '{zone.ZoneId}'.");

            if (layout != null)
            {
                for (int i = 0; i < layout.Placements.Count; i++)
                {
                    var p = layout.Placements[i];
                    if (IsIgnored(p.PlacementId, ignorePlacementId))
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
            string ignorePlacementId)
        {
            if (layout == null || string.IsNullOrWhiteSpace(candidate.ParentPlacementId))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentNotFound, "ParentPlacementId is required for AttachedSurface placement.");

            if (string.Equals(candidate.PlacementId, candidate.ParentPlacementId, StringComparison.OrdinalIgnoreCase))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentCycleDetected, "Placement cannot parent itself.");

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

            // Child pose is expressed in parent surface local space (centered on surface).
            HubBounds3 surfaceLocalBounds = HubBounds3.FromCenterAndSize(
                new HubVec3(0f, parentSpec.SurfaceBoundsSize.Y * 0.5f, 0f),
                new HubVec3(parentSpec.SurfaceBoundsSize.X, Math.Max(0.5f, parentSpec.SurfaceBoundsSize.Y), parentSpec.SurfaceBoundsSize.Z));
            HubBounds3 childBox = HubBounds3.ComputeFootprint(candidate.LocalPose, spec.FootprintSize, spec.ClearanceMargin);
            if (childBox.Min.X < surfaceLocalBounds.Min.X - 0.01f || childBox.Max.X > surfaceLocalBounds.Max.X + 0.01f ||
                childBox.Min.Z < surfaceLocalBounds.Min.Z - 0.01f || childBox.Max.Z > surfaceLocalBounds.Max.Z + 0.01f)
            {
                return PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds, $"Child exceeds parent surface bounds on '{parent.PlacementId}'.");
            }

            // Sibling collision on the same parent
            for (int i = 0; i < layout.Placements.Count; i++)
            {
                var p = layout.Placements[i];
                if (IsIgnored(p.PlacementId, ignorePlacementId))
                    continue;
                if (p.Kind != HubPlacementKind.AttachedSurface ||
                    !string.Equals(p.ParentPlacementId, parent.PlacementId, StringComparison.OrdinalIgnoreCase))
                    continue;

                HubVec3 otherSize = catalog.TryGet(p.DecorationId, out DecorationSpec otherSpec) ? otherSpec.FootprintSize : HubVec3.One;
                float otherMargin = otherSpec != null ? otherSpec.ClearanceMargin : 0f;
                HubBounds3 otherBox = HubBounds3.ComputeFootprint(p.LocalPose, otherSize, otherMargin);
                if (childBox.Intersects(otherBox))
                    return PlacementValidationResult.Fail(PlacementFailureReason.FootprintCollision, $"Overlaps sibling '{p.PlacementId}' on parent surface.", p.PlacementId);
            }

            return PlacementValidationResult.Valid;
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
    }
}
