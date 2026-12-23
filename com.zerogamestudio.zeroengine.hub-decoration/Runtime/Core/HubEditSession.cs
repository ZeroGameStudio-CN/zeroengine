using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    /// <summary>
    /// Transactional hub editing session with deterministic validation, bounded Undo/Redo stack,
    /// preset management, atomic Commit/Revert, and fail-closed read-only enforcement when visiting
    /// a remote host's base.
    /// </summary>
    public sealed class HubEditSession
    {
        public const int DefaultMaxUndoDepth = 64;

        private readonly Dictionary<string, HubRoomDescriptor> _roomsById =
            new Dictionary<string, HubRoomDescriptor>(StringComparer.OrdinalIgnoreCase);
        private readonly HubDecorationCatalog _catalog;
        private readonly IDecorationOwnershipProvider _ownership;
        private readonly IHubLayoutStore _store;
        private readonly Func<HubAuthorityMode> _authorityReader;
        private readonly int _maxUndoDepth;

        private readonly List<HubLayoutDocument> _undoStack = new List<HubLayoutDocument>();
        private readonly List<HubLayoutDocument> _redoStack = new List<HubLayoutDocument>();

        private HubLayoutDocument _baselineDocument;
        private HubLayoutDocument _workingDocument;
        private int _nextGeneratedId = 1;

        public HubLayoutDocument WorkingDocument => _workingDocument;
        public HubAuthorityMode AuthorityMode => _authorityReader != null ? _authorityReader() : HubAuthorityMode.LocalOwned;
        public bool IsReadOnly => AuthorityMode != HubAuthorityMode.LocalOwned;
        public bool IsDirty { get; private set; }
        public bool CanUndo => !IsReadOnly && _undoStack.Count > 0;
        public bool CanRedo => !IsReadOnly && _redoStack.Count > 0;

        public event Action<HubLayoutDocument> OnWorkingDocumentChanged;

        public HubEditSession(
            IEnumerable<HubRoomDescriptor> roomDescriptors,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            IHubLayoutStore store,
            HubLayoutDocument initialDocument,
            Func<HubAuthorityMode> authorityReader = null,
            int maxUndoDepth = DefaultMaxUndoDepth)
        {
            if (roomDescriptors != null)
            {
                foreach (var r in roomDescriptors)
                {
                    if (r != null && !_roomsById.ContainsKey(r.RoomBindingId))
                        _roomsById[r.RoomBindingId] = r;
                }
            }

            _catalog = catalog ?? new HubDecorationCatalog(Array.Empty<DecorationSpec>());
            _ownership = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            _store = store;
            _authorityReader = authorityReader;
            _maxUndoDepth = Math.Max(4, maxUndoDepth);

            _baselineDocument = (initialDocument ?? new HubLayoutDocument()).Clone();
            _baselineDocument.ReconcileWithCatalog(_catalog);
            _workingDocument = _baselineDocument.Clone();
        }

        public void RegisterRoom(HubRoomDescriptor room)
        {
            if (room != null)
                _roomsById[room.RoomBindingId] = room;
        }

        public PlacementValidationResult TryPlace(
            string roomBindingId,
            HubPlacementKind kind,
            string targetId,
            string decorationId,
            HubLocalPose localPose,
            out DecorationPlacement placed,
            string variantId = null,
            string parentPlacementId = null,
            bool replaceOccupiedSlot = true,
            string explicitPlacementId = null)
        {
            placed = null;
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "Cannot edit in RemoteReadOnly mode.");

            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom, $"Unknown room '{roomBindingId}'.");

            // Snap Track/Zone poses before validating
            HubLocalPose snappedPose = SnapPose(roomDesc, kind, targetId, localPose);
            string resolvedVariant = ResolveDefaultVariant(decorationId, variantId);
            string id = !string.IsNullOrWhiteSpace(explicitPlacementId) ? explicitPlacementId.Trim() : GeneratePlacementId(roomDesc.RoomBindingId);

            var candidate = new DecorationPlacement(id, kind, targetId, decorationId, snappedPose, resolvedVariant, parentPlacementId);
            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc,
                _workingDocument,
                _catalog,
                _ownership,
                candidate,
                ignorePlacementId: null,
                allowReplaceOccupiedSlot: replaceOccupiedSlot);

            if (!result.IsValid)
                return result;

            PushUndoSnapshot();
            HubRoomLayout roomLayout = _workingDocument.GetOrCreateRoom(roomDesc.RoomBindingId, roomDesc.DefaultBaseThemeId);
            if (replaceOccupiedSlot && kind == HubPlacementKind.Slot)
            {
                var existing = roomLayout.FindInSlot(targetId);
                if (existing != null)
                    RemoveWithChildren(roomLayout, existing.PlacementId);
            }

            roomLayout.Placements.Add(candidate);
            placed = candidate;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryMoveOrRetarget(
            string roomBindingId,
            string placementId,
            HubPlacementKind newKind,
            string newTargetId,
            HubLocalPose newLocalPose,
            string newParentPlacementId = null,
            bool replaceOccupiedSlot = false)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom);
            if (!_workingDocument.TryGetRoom(roomDesc.RoomBindingId, out HubRoomLayout roomLayout))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement current = roomLayout.FindByPlacementId(placementId);
            if (current == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Placement '{placementId}' not found.");

            HubLocalPose snapped = SnapPose(roomDesc, newKind, newTargetId, newLocalPose);
            DecorationPlacement updated = current.WithTarget(newKind, newTargetId, snapped, newParentPlacementId);

            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc,
                _workingDocument,
                _catalog,
                _ownership,
                updated,
                ignorePlacementId: current.PlacementId,
                allowReplaceOccupiedSlot: replaceOccupiedSlot);

            if (!result.IsValid)
                return result;

            PushUndoSnapshot();
            roomLayout = _workingDocument.GetOrCreateRoom(roomDesc.RoomBindingId, roomDesc.DefaultBaseThemeId);
            if (replaceOccupiedSlot && newKind == HubPlacementKind.Slot)
            {
                var occupant = roomLayout.FindInSlot(newTargetId);
                if (occupant != null && !string.Equals(occupant.PlacementId, current.PlacementId, StringComparison.OrdinalIgnoreCase))
                    RemoveWithChildren(roomLayout, occupant.PlacementId);
            }

            ReplacePlacementInList(roomLayout, updated);
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryReplacePlacement(
            string roomBindingId,
            string existingPlacementId,
            string newDecorationId,
            HubLocalPose newLocalPose,
            out DecorationPlacement placed,
            string variantId = null)
        {
            placed = null;
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "Cannot edit in RemoteReadOnly mode.");
            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom, $"Unknown room '{roomBindingId}'.");
            if (!_workingDocument.TryGetRoom(roomDesc.RoomBindingId, out HubRoomLayout roomLayout))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement existing = roomLayout.FindByPlacementId(existingPlacementId);
            if (existing == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget, $"Placement '{existingPlacementId}' not found.");

            HubLocalPose snappedPose = SnapPose(roomDesc, existing.Kind, existing.TargetId, newLocalPose);
            string resolvedVariant = ResolveDefaultVariant(newDecorationId, variantId);
            string id = GeneratePlacementId(roomDesc.RoomBindingId);

            var candidate = new DecorationPlacement(
                id,
                existing.Kind,
                existing.TargetId,
                newDecorationId,
                snappedPose,
                resolvedVariant,
                existing.ParentPlacementId);

            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc,
                _workingDocument,
                _catalog,
                _ownership,
                candidate,
                ignorePlacementId: existing.PlacementId,
                allowReplaceOccupiedSlot: existing.Kind == HubPlacementKind.Slot);

            if (!result.IsValid)
                return result;

            PushUndoSnapshot();
            roomLayout = _workingDocument.GetOrCreateRoom(roomDesc.RoomBindingId, roomDesc.DefaultBaseThemeId);
            RemoveWithChildren(roomLayout, existing.PlacementId);
            roomLayout.Placements.Add(candidate);
            placed = candidate;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryFlipX(string roomBindingId, string placementId)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom);
            if (!_workingDocument.TryGetRoom(roomDesc.RoomBindingId, out HubRoomLayout roomLayout))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement current = roomLayout.FindByPlacementId(placementId);
            if (current == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement flipped = current.WithPose(current.LocalPose.WithFlipX(!current.LocalPose.FlipX));
            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc, _workingDocument, _catalog, _ownership, flipped, ignorePlacementId: current.PlacementId);
            if (!result.IsValid)
                return result;

            PushUndoSnapshot();
            ReplacePlacementInList(roomLayout, flipped);
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TrySetVariant(string roomBindingId, string placementId, string variantId)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom);
            if (!_workingDocument.TryGetRoom(roomDesc.RoomBindingId, out HubRoomLayout roomLayout))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement current = roomLayout.FindByPlacementId(placementId);
            if (current == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement updated = current.WithVariant(variantId);
            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc, _workingDocument, _catalog, _ownership, updated, ignorePlacementId: current.PlacementId);
            if (!result.IsValid)
                return result;

            PushUndoSnapshot();
            ReplacePlacementInList(roomLayout, updated);
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TrySwapSlots(string roomBindingId, string slotIdA, string slotIdB)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom);
            if (!roomDesc.TryGetSlot(slotIdA, out _) || !roomDesc.TryGetSlot(slotIdB, out _))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);
            if (string.Equals(slotIdA, slotIdB, StringComparison.OrdinalIgnoreCase))
                return PlacementValidationResult.Valid;
            if (!_workingDocument.TryGetRoom(roomDesc.RoomBindingId, out HubRoomLayout roomLayout))
                return PlacementValidationResult.Valid;

            DecorationPlacement a = roomLayout.FindInSlot(slotIdA);
            DecorationPlacement b = roomLayout.FindInSlot(slotIdB);
            if (a == null && b == null)
                return PlacementValidationResult.Valid;

            // Validate swap on a cloned sandbox document so partial moves never leak on failure.
            HubLayoutDocument sandbox = _workingDocument.Clone();
            HubRoomLayout sandboxRoom = sandbox.GetOrCreateRoom(roomDesc.RoomBindingId);
            if (a != null) sandboxRoom.Placements.RemoveAll(p => string.Equals(p.PlacementId, a.PlacementId, StringComparison.OrdinalIgnoreCase));
            if (b != null) sandboxRoom.Placements.RemoveAll(p => string.Equals(p.PlacementId, b.PlacementId, StringComparison.OrdinalIgnoreCase));

            if (a != null)
            {
                var movedA = a.WithTarget(HubPlacementKind.Slot, slotIdB, HubLocalPose.Identity.WithFlipX(a.LocalPose.FlipX));
                var checkA = HubPlacementValidator.ValidatePlacement(roomDesc, sandbox, _catalog, _ownership, movedA);
                if (!checkA.IsValid) return checkA;
                sandboxRoom.Placements.Add(movedA);
            }

            if (b != null)
            {
                var movedB = b.WithTarget(HubPlacementKind.Slot, slotIdA, HubLocalPose.Identity.WithFlipX(b.LocalPose.FlipX));
                var checkB = HubPlacementValidator.ValidatePlacement(roomDesc, sandbox, _catalog, _ownership, movedB);
                if (!checkB.IsValid) return checkB;
                sandboxRoom.Placements.Add(movedB);
            }

            PushUndoSnapshot();
            _workingDocument = sandbox;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryRemove(
            string roomBindingId,
            string placementId,
            HubParentRemovePolicy childPolicy = HubParentRemovePolicy.CascadeRemoveChildren)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!_workingDocument.TryGetRoom(roomBindingId, out HubRoomLayout roomLayout))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom);

            DecorationPlacement target = roomLayout.FindByPlacementId(placementId);
            if (target == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            if (childPolicy == HubParentRemovePolicy.BlockIfHasChildren && HasDirectChildren(roomLayout, target.PlacementId))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentHasChildren, $"Placement '{placementId}' has stacked children.");

            PushUndoSnapshot();
            RemoveWithChildren(roomLayout, target.PlacementId);
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryClearRoom(string roomBindingId)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!_workingDocument.TryGetRoom(roomBindingId, out HubRoomLayout roomLayout) || roomLayout.Placements.Count == 0)
                return PlacementValidationResult.Valid;

            PushUndoSnapshot();
            roomLayout.Placements.Clear();
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TrySetBaseTheme(string roomBindingId, string baseThemeId)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!TryGetRoomDescriptor(roomBindingId, out HubRoomDescriptor roomDesc))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownRoom);

            PushUndoSnapshot();
            HubRoomLayout roomLayout = _workingDocument.GetOrCreateRoom(roomDesc.RoomBindingId, roomDesc.DefaultBaseThemeId);
            roomLayout.BaseThemeId = (baseThemeId ?? string.Empty).Trim();
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TrySetFestivalOverlayMode(HubFestivalOverlayMode mode)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (_workingDocument.FestivalOverlayMode == mode)
                return PlacementValidationResult.Valid;

            PushUndoSnapshot();
            _workingDocument.FestivalOverlayMode = mode;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TrySavePreset(string presetId, string displayName = null)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (string.IsNullOrWhiteSpace(presetId))
                return PlacementValidationResult.Fail(PlacementFailureReason.PresetNotFound);

            PushUndoSnapshot();
            var preset = new HubLayoutPreset(presetId, displayName);
            foreach (var kv in _workingDocument.Rooms)
                preset.Rooms[kv.Key] = kv.Value.Clone();
            _workingDocument.Presets[preset.PresetId] = preset;
            _workingDocument.ActivePresetId = preset.PresetId;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryApplyPreset(string presetId)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (string.IsNullOrWhiteSpace(presetId) || !_workingDocument.Presets.TryGetValue(presetId.Trim(), out HubLayoutPreset preset))
                return PlacementValidationResult.Fail(PlacementFailureReason.PresetNotFound, $"Preset '{presetId}' not found.");

            PushUndoSnapshot();
            _workingDocument.Rooms.Clear();
            foreach (var kv in preset.Rooms)
                _workingDocument.Rooms[kv.Key] = kv.Value.Clone();
            _workingDocument.ActivePresetId = preset.PresetId;
            _workingDocument.ReconcileWithCatalog(_catalog);
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public bool Undo()
        {
            if (!CanUndo)
                return false;

            _redoStack.Add(_workingDocument.Clone());
            _workingDocument = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            IsDirty = true;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
            return true;
        }

        public bool Redo()
        {
            if (!CanRedo)
                return false;

            _undoStack.Add(_workingDocument.Clone());
            _workingDocument = _redoStack[_redoStack.Count - 1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            IsDirty = true;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
            return true;
        }

        public PlacementValidationResult TryCommit(out HubLayoutDocument committedDocument)
        {
            committedDocument = null;
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "Cannot commit in RemoteReadOnly mode.");

            HubLayoutDocument candidate = _workingDocument.Clone();
            candidate.Revision = unchecked(_baselineDocument.Revision + 1u);
            if (candidate.Revision == 0u) candidate.Revision = 1u;

            if (_store != null && !_store.TrySave(candidate))
                return PlacementValidationResult.Fail(PlacementFailureReason.StoreWriteRejected, "Layout store rejected save (write-protected or I/O error).");

            _baselineDocument = candidate.Clone();
            _workingDocument = candidate.Clone();
            _undoStack.Clear();
            _redoStack.Clear();
            IsDirty = false;
            committedDocument = candidate;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
            return PlacementValidationResult.Valid;
        }

        public void Revert()
        {
            _workingDocument = _baselineDocument.Clone();
            _undoStack.Clear();
            _redoStack.Clear();
            IsDirty = false;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
        }

        private bool TryGetRoomDescriptor(string roomBindingId, out HubRoomDescriptor room)
        {
            room = null;
            return !string.IsNullOrWhiteSpace(roomBindingId) && _roomsById.TryGetValue(roomBindingId.Trim(), out room);
        }

        private HubLocalPose SnapPose(HubRoomDescriptor room, HubPlacementKind kind, string targetId, HubLocalPose pose)
        {
            if (kind == HubPlacementKind.Track && room.TryGetTrack(targetId, out HubTrackDescriptor track))
            {
                float d = track.ProjectDistance(pose.Position, out _);
                return pose.WithPosition(track.EvaluatePosition(d));
            }

            if (kind == HubPlacementKind.Zone && room.TryGetZone(targetId, out HubZoneDescriptor zone))
            {
                return pose.WithPosition(zone.SnapPosition(pose.Position));
            }

            return pose;
        }

        private string ResolveDefaultVariant(string decorationId, string variantId)
        {
            if (!string.IsNullOrWhiteSpace(variantId))
                return variantId.Trim();
            return _catalog.TryGet(decorationId, out DecorationSpec spec) ? spec.DefaultVariantId : string.Empty;
        }

        private string GeneratePlacementId(string roomId)
        {
            while (true)
            {
                string candidate = $"{roomId}_p{_nextGeneratedId++:D4}";
                if (!_workingDocument.TryGetRoom(roomId, out var r) || r.FindByPlacementId(candidate) == null)
                    return candidate;
            }
        }

        private void PushUndoSnapshot()
        {
            _undoStack.Add(_workingDocument.Clone());
            if (_undoStack.Count > _maxUndoDepth)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        private void MarkDirtyAndNotify()
        {
            IsDirty = true;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
        }

        private static bool HasDirectChildren(HubRoomLayout room, string parentId)
        {
            for (int i = 0; i < room.Placements.Count; i++)
            {
                if (string.Equals(room.Placements[i].ParentPlacementId, parentId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void RemoveWithChildren(HubRoomLayout room, string rootId)
        {
            var toRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rootId };
            bool added;
            do
            {
                added = false;
                for (int i = 0; i < room.Placements.Count; i++)
                {
                    var p = room.Placements[i];
                    if (!string.IsNullOrEmpty(p.ParentPlacementId) &&
                        toRemove.Contains(p.ParentPlacementId) &&
                        toRemove.Add(p.PlacementId))
                    {
                        added = true;
                    }
                }
            } while (added);

            room.Placements.RemoveAll(p => toRemove.Contains(p.PlacementId));
        }

        private static void ReplacePlacementInList(HubRoomLayout room, DecorationPlacement updated)
        {
            for (int i = 0; i < room.Placements.Count; i++)
            {
                if (string.Equals(room.Placements[i].PlacementId, updated.PlacementId, StringComparison.OrdinalIgnoreCase))
                {
                    room.Placements[i] = updated;
                    return;
                }
            }
        }
    }
}
