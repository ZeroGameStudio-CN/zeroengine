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
        private ulong _baselineFingerprint;
        private int _nextGeneratedId = 1;
        private bool _suppressNotificationsAndUndo;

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
            _baselineFingerprint = ComputeDocumentFingerprint(_baselineDocument);
        }

        /// <summary>
        /// Executes multiple mutations atomically on a cloned sandbox session.
        /// If any step fails, the working document, undo history, and dirty flag remain completely untouched.
        /// On success, commits the entire batch as ONE undo entry and ONE change notification.
        /// </summary>
        public PlacementValidationResult TryExecuteBatch(Func<HubEditSession, PlacementValidationResult> batchAction)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "Cannot edit in read-only mode.");
            if (batchAction == null)
                return PlacementValidationResult.Valid;

            var sandbox = new HubEditSession(
                _roomsById.Values,
                _catalog,
                _ownership,
                store: null,
                initialDocument: _workingDocument,
                authorityReader: _authorityReader,
                maxUndoDepth: 4)
            {
                _nextGeneratedId = _nextGeneratedId,
                _suppressNotificationsAndUndo = true
            };

            PlacementValidationResult result = batchAction(sandbox);
            if (!result.IsValid)
                return result;

            PushUndoSnapshot();
            _workingDocument = sandbox._workingDocument;
            _nextGeneratedId = Math.Max(_nextGeneratedId, sandbox._nextGeneratedId);
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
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

            // Validate on an isolated sandbox copy so ancestor-promotion guards, slot replacement cascades,
            // and stacked children re-validation (e.g. moving a parent into an AllowStacking=false zone) are exact.
            HubLayoutDocument sandbox = _workingDocument.Clone();
            HubRoomLayout sandboxRoom = sandbox.GetOrCreateRoom(roomDesc.RoomBindingId, roomDesc.DefaultBaseThemeId);

            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc,
                sandbox,
                _catalog,
                _ownership,
                updated,
                ignorePlacementId: current.PlacementId,
                allowReplaceOccupiedSlot: replaceOccupiedSlot);

            if (!result.IsValid)
                return result;

            if (replaceOccupiedSlot && newKind == HubPlacementKind.Slot)
            {
                var occupant = sandboxRoom.FindInSlot(newTargetId);
                if (occupant != null && !string.Equals(occupant.PlacementId, current.PlacementId, StringComparison.OrdinalIgnoreCase))
                    RemoveWithChildren(sandboxRoom, occupant.PlacementId);
            }

            if (sandboxRoom.FindByPlacementId(current.PlacementId) == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.InvalidTargetCombination, $"Moving '{current.PlacementId}' would remove itself.");

            ReplacePlacementInList(sandboxRoom, updated);

            // Re-validate any stacked children of the moved placement under the new target/zone rules.
            if (HasDirectChildren(sandboxRoom, updated.PlacementId))
            {
                var childIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                HubPlacementValidator.CollectSubtreeIds(sandboxRoom, updated.PlacementId, childIds);
                childIds.Remove(updated.PlacementId);
                foreach (string childId in childIds)
                {
                    var child = sandboxRoom.FindByPlacementId(childId);
                    if (child == null) continue;
                    var childCheck = HubPlacementValidator.ValidatePlacement(
                        roomDesc,
                        sandbox,
                        _catalog,
                        _ownership,
                        child,
                        ignorePlacementId: child.PlacementId,
                        allowReplaceOccupiedSlot: false);
                    if (!childCheck.IsValid)
                        return childCheck;
                }
            }

            PushUndoSnapshot();
            _workingDocument = sandbox;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryReplacePlacement(
            string roomBindingId,
            string existingPlacementId,
            string newDecorationId,
            HubLocalPose newLocalPose,
            out DecorationPlacement placed,
            string variantId = null,
            bool preservePlacementId = true)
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
            string id = preservePlacementId ? existing.PlacementId : GeneratePlacementId(roomDesc.RoomBindingId);

            var candidate = new DecorationPlacement(
                id,
                existing.Kind,
                existing.TargetId,
                newDecorationId,
                snappedPose,
                resolvedVariant,
                existing.ParentPlacementId);

            // Exclude existing AND all stacked descendants that will be cascade-removed so stock & budget reflect final state.
            var removalSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HubPlacementValidator.CollectSubtreeIds(roomLayout, existing.PlacementId, removalSet);

            var result = HubPlacementValidator.ValidatePlacement(
                roomDesc,
                _workingDocument,
                _catalog,
                _ownership,
                candidate,
                ignorePlacementIds: removalSet,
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

            string trimmedId = presetId.Trim();
            if (!_workingDocument.Presets.ContainsKey(trimmedId) &&
                _workingDocument.Presets.Count >= HubPresentationSnapshotCodec.MaxPresets)
            {
                return PlacementValidationResult.Fail(
                    PlacementFailureReason.DocumentLimitExceeded,
                    $"Preset count cannot exceed {HubPresentationSnapshotCodec.MaxPresets}.");
            }

            HubLayoutDocument candidate = _workingDocument.Clone();
            var preset = new HubLayoutPreset(trimmedId, displayName);
            foreach (var kv in candidate.Rooms)
                preset.Rooms[kv.Key] = kv.Value.Clone();
            candidate.Presets[preset.PresetId] = preset;
            candidate.ActivePresetId = preset.PresetId;

            if (!HubPresentationSnapshotCodec.TryEncodeDocument(candidate, out _, out string limitErr))
                return PlacementValidationResult.Fail(PlacementFailureReason.DocumentLimitExceeded, limitErr);

            PushUndoSnapshot();
            _workingDocument = candidate;
            MarkDirtyAndNotify();
            return PlacementValidationResult.Valid;
        }

        public PlacementValidationResult TryApplyPreset(string presetId)
        {
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (string.IsNullOrWhiteSpace(presetId) || !_workingDocument.Presets.TryGetValue(presetId.Trim(), out HubLayoutPreset preset))
                return PlacementValidationResult.Fail(PlacementFailureReason.PresetNotFound, $"Preset '{presetId}' not found.");

            // Validate preset against current ownership, budgets, and room descriptors on a candidate copy before mutating.
            HubLayoutDocument candidate = _workingDocument.Clone();
            candidate.Rooms.Clear();
            foreach (var kv in preset.Rooms)
                candidate.Rooms[kv.Key] = kv.Value.Clone();
            candidate.ActivePresetId = preset.PresetId;
            candidate.ReconcileWithCatalog(_catalog);

            var check = HubPlacementValidator.ValidateDocument(candidate, _roomsById, _catalog, _ownership);
            if (!check.IsValid)
                return check;

            PushUndoSnapshot();
            _workingDocument = candidate;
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
            IsDirty = ComputeDocumentFingerprint(_workingDocument) != _baselineFingerprint;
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
            IsDirty = ComputeDocumentFingerprint(_workingDocument) != _baselineFingerprint;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
            return true;
        }

        public PlacementValidationResult TryCommit(out HubLayoutDocument committedDocument)
        {
            committedDocument = null;
            if (IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "Cannot commit in read-only mode.");

            HubLayoutDocument candidate = _workingDocument.Clone();
            candidate.ReconcileWithCatalog(_catalog);

            // Re-validate current stock/budgets/rules before persisting so revoked stock cannot slip past commit.
            var docValidation = HubPlacementValidator.ValidateDocument(candidate, _roomsById, _catalog, _ownership);
            if (!docValidation.IsValid)
                return docValidation;

            candidate.Revision = unchecked(_baselineDocument.Revision + 1u);
            if (candidate.Revision == 0u) candidate.Revision = 1u;

            // Pre-flight persistence codec limits BEFORE writing so we can never emit a document our own decoder rejects.
            if (!HubPresentationSnapshotCodec.TryEncodeDocument(candidate, out _, out string encodeErr))
                return PlacementValidationResult.Fail(PlacementFailureReason.DocumentLimitExceeded, encodeErr);

            if (_store is IVersionedHubLayoutStore versionedStore)
            {
                if (!versionedStore.TrySaveIfExpectedRevision(_baselineDocument.Revision, candidate, out uint actualRev))
                {
                    if (versionedStore.HasStoredDocument && actualRev != _baselineDocument.Revision)
                        return PlacementValidationResult.Fail(PlacementFailureReason.RevisionConflict, $"Expected baseline revision {_baselineDocument.Revision}, but store is at revision {actualRev}.");
                    return PlacementValidationResult.Fail(PlacementFailureReason.StoreWriteRejected, "Layout store rejected save (write-protected or I/O error).");
                }
            }
            else if (_store != null && !_store.TrySave(candidate))
            {
                return PlacementValidationResult.Fail(PlacementFailureReason.StoreWriteRejected, "Layout store rejected save (write-protected or I/O error).");
            }

            _baselineDocument = candidate.Clone();
            _workingDocument = candidate.Clone();
            _baselineFingerprint = ComputeDocumentFingerprint(_baselineDocument);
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
                if (!_workingDocument.TryGetRoom(roomId, out var r) || !r.ContainsPlacementId(candidate))
                    return candidate;
            }
        }

        private void PushUndoSnapshot()
        {
            if (_suppressNotificationsAndUndo)
                return;

            _undoStack.Add(_workingDocument.Clone());
            if (_undoStack.Count > _maxUndoDepth)
                _undoStack.RemoveAt(0);
            _redoStack.Clear();
        }

        private void MarkDirtyAndNotify()
        {
            if (_suppressNotificationsAndUndo)
            {
                IsDirty = true;
                return;
            }

            IsDirty = ComputeDocumentFingerprint(_workingDocument) != _baselineFingerprint;
            OnWorkingDocumentChanged?.Invoke(_workingDocument);
        }

        private static ulong ComputeDocumentFingerprint(HubLayoutDocument doc)
        {
            if (doc == null)
                return 0UL;

            ulong h = HubHashUtility.FnvOffsetBasis;
            h = HubHashUtility.CombineString(h, doc.ActivePresetId);
            h = HubHashUtility.CombineByte(h, (byte)doc.FestivalOverlayMode);

            var roomKeys = new List<string>(doc.Rooms.Keys);
            roomKeys.Sort(StringComparer.OrdinalIgnoreCase);
            h = HubHashUtility.CombineInt32(h, roomKeys.Count);
            for (int r = 0; r < roomKeys.Count; r++)
            {
                var room = doc.Rooms[roomKeys[r]];
                h = HubHashUtility.CombineString(h, room.RoomBindingId);
                h = HubHashUtility.CombineString(h, room.BaseThemeId);
                h = HubHashUtility.CombineInt32(h, room.Placements.Count);
                for (int i = 0; i < room.Placements.Count; i++)
                {
                    var p = room.Placements[i];
                    h = HubHashUtility.CombineString(h, p.PlacementId);
                    h = HubHashUtility.CombineByte(h, (byte)p.Kind);
                    h = HubHashUtility.CombineString(h, p.TargetId);
                    h = HubHashUtility.CombineString(h, p.ParentPlacementId);
                    h = HubHashUtility.CombineString(h, p.DecorationId);
                    h = HubHashUtility.CombineString(h, p.VariantId);
                    h = HubHashUtility.CombinePose(h, p.LocalPose);
                }
            }

            var presetKeys = new List<string>(doc.Presets.Keys);
            presetKeys.Sort(StringComparer.OrdinalIgnoreCase);
            h = HubHashUtility.CombineInt32(h, presetKeys.Count);
            for (int pi = 0; pi < presetKeys.Count; pi++)
            {
                var pr = doc.Presets[presetKeys[pi]];
                h = HubHashUtility.CombineString(h, pr.PresetId);
                h = HubHashUtility.CombineString(h, pr.DisplayName);
                h = HubHashUtility.CombineInt32(h, pr.Rooms.Count);
            }

            return h;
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
