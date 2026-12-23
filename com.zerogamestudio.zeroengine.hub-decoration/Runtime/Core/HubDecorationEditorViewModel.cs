using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    public enum HubEditorTargetKind : byte
    {
        Slot = 0,
        Zone = 1
    }

    public sealed class HubEditorQuickAction
    {
        public string ActionId { get; }
        public string Label { get; }
        public bool RequiresWriteAuthority { get; }
        public Action Invoke { get; }

        public HubEditorQuickAction(string actionId, string label, Action invoke, bool requiresWriteAuthority = true)
        {
            ActionId = (actionId ?? string.Empty).Trim();
            Label = label ?? string.Empty;
            Invoke = invoke;
            RequiresWriteAuthority = requiresWriteAuthority;
        }
    }

    /// <summary>
    /// Declarative layout preset slot surfaced in the top bar (e.g. 方案 1 / 方案 2 / 方案 3).
    /// When <see cref="CustomApply"/> is null, the ViewModel automatically persists and loads through
    /// <see cref="HubEditSession.TrySavePreset"/> and <see cref="HubEditSession.TryApplyPreset"/>.
    /// </summary>
    public sealed class HubEditorPresetSlot
    {
        public string PresetId { get; }
        public string DisplayName { get; }
        public Action<HubEditSession> CustomApply { get; }

        public HubEditorPresetSlot(string presetId, string displayName, Action<HubEditSession> customApply = null)
        {
            PresetId = string.IsNullOrWhiteSpace(presetId) ? "preset_1" : presetId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? PresetId : displayName.Trim();
            CustomApply = customApply;
        }
    }

    public readonly struct HubEditorPresetView
    {
        public string PresetId { get; }
        public string DisplayName { get; }
        public bool IsActive { get; }
        public bool HasSavedLayout { get; }

        public HubEditorPresetView(string presetId, string displayName, bool isActive, bool hasSavedLayout)
        {
            PresetId = presetId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            IsActive = isActive;
            HasSavedLayout = hasSavedLayout;
        }
    }

    public readonly struct HubEditorSlotSummary
    {
        public int Index { get; }
        public int TotalCount { get; }
        public string SlotId { get; }
        public string DisplayName { get; }
        public HubSlotFestivalPolicy FestivalPolicy { get; }
        public DecorationPlacement Occupant { get; }
        public bool IsSuspendedByFestival { get; }
        public string BlockingFestivalId { get; }
        public HubVec3 AnchorLocalPosition { get; }
        public bool IsDedicatedFestivalSlot { get; }
        public string FestivalOccupantId { get; }

        public bool HasAnyOccupant => Occupant != null || !string.IsNullOrEmpty(FestivalOccupantId);

        public HubEditorSlotSummary(
            int index,
            int totalCount,
            string slotId,
            string displayName,
            HubSlotFestivalPolicy festivalPolicy,
            DecorationPlacement occupant,
            bool isSuspendedByFestival,
            string blockingFestivalId,
            HubVec3 anchorLocalPosition,
            bool isDedicatedFestivalSlot = false,
            string festivalOccupantId = "")
        {
            Index = index;
            TotalCount = totalCount;
            SlotId = slotId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            FestivalPolicy = festivalPolicy;
            Occupant = occupant;
            IsSuspendedByFestival = isSuspendedByFestival;
            BlockingFestivalId = blockingFestivalId ?? string.Empty;
            AnchorLocalPosition = anchorLocalPosition;
            IsDedicatedFestivalSlot = isDedicatedFestivalSlot;
            FestivalOccupantId = festivalOccupantId ?? string.Empty;
        }
    }

    public readonly struct HubEditorZoneSummary
    {
        public int Index { get; }
        public int TotalCount { get; }
        public string ZoneId { get; }
        public string DisplayName { get; }
        public HubZoneOrientation Orientation { get; }
        public HubBounds3 Bounds { get; }
        public float GridCellSize { get; }
        public HubRotationMode RotationMode { get; }
        public bool AllowFlipX { get; }
        public int PlacementCount { get; }

        public HubEditorZoneSummary(
            int index,
            int totalCount,
            string zoneId,
            string displayName,
            HubZoneOrientation orientation,
            HubBounds3 bounds,
            float gridCellSize,
            HubRotationMode rotationMode,
            bool allowFlipX,
            int placementCount)
        {
            Index = index;
            TotalCount = totalCount;
            ZoneId = zoneId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            Orientation = orientation;
            Bounds = bounds;
            GridCellSize = gridCellSize;
            RotationMode = rotationMode;
            AllowFlipX = allowFlipX;
            PlacementCount = placementCount;
        }
    }

    public readonly struct HubEditorZonePlacementSummary
    {
        public string PlacementId { get; }
        public string ZoneId { get; }
        public string DecorationId { get; }
        public string DisplayName { get; }
        public string VariantId { get; }
        public HubLocalPose LocalPose { get; }
        public HubVec3 FootprintSize { get; }
        public HubZoneOrientation Orientation { get; }
        public bool IsSelected { get; }
        public bool IsSuspendedByFestival { get; }
        public string BlockingFestivalId { get; }

        public HubEditorZonePlacementSummary(
            string placementId,
            string zoneId,
            string decorationId,
            string displayName,
            string variantId,
            HubLocalPose localPose,
            HubVec3 footprintSize,
            HubZoneOrientation orientation,
            bool isSelected,
            bool isSuspendedByFestival = false,
            string blockingFestivalId = "")
        {
            PlacementId = placementId ?? string.Empty;
            ZoneId = zoneId ?? string.Empty;
            DecorationId = decorationId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            VariantId = variantId ?? string.Empty;
            LocalPose = localPose;
            FootprintSize = footprintSize;
            Orientation = orientation;
            IsSelected = isSelected;
            IsSuspendedByFestival = isSuspendedByFestival;
            BlockingFestivalId = blockingFestivalId ?? string.Empty;
        }
    }

    public readonly struct HubEditorCatalogItemView
    {
        public string DecorationId { get; }
        public string DisplayName { get; }
        public string Category { get; }
        public bool IsUnlocked { get; }
        public bool IsInfiniteStock { get; }
        public int OwnedCount { get; }
        public int RemainingCount { get; }
        public bool IsTagCompatible { get; }
        public bool CanPlace { get; }
        public bool IsEquippedInSelectedSlot { get; }
        public int ComplexityCost { get; }
        public bool IsSeasonalItem { get; }

        public HubEditorCatalogItemView(
            string decorationId,
            string displayName,
            string category,
            bool isUnlocked,
            bool isInfiniteStock,
            int ownedCount,
            int remainingCount,
            bool isTagCompatible,
            bool canPlace,
            bool isEquippedInSelectedSlot,
            int complexityCost = 1,
            bool isSeasonalItem = false)
        {
            DecorationId = decorationId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            Category = category ?? string.Empty;
            IsUnlocked = isUnlocked;
            IsInfiniteStock = isInfiniteStock;
            OwnedCount = ownedCount;
            RemainingCount = remainingCount;
            IsTagCompatible = isTagCompatible;
            CanPlace = canPlace;
            IsEquippedInSelectedSlot = isEquippedInSelectedSlot;
            ComplexityCost = Math.Max(1, complexityCost);
            IsSeasonalItem = isSeasonalItem;
        }
    }

    /// <summary>
    /// Immutable snapshot of all UI state needed by either <c>ZeroEngine.HubDecoration.UI.HubDecorationEditorPanel</c>
    /// or any custom game-specific UI view. Pure C# with zero UnityEngine references.
    /// Supports Slots, 2D/2.5D/3D Grid Zones (<see cref="HubZoneOrientation"/>), live collision footprints,
    /// X/Y/Z placement &amp; nudging, rotation, and <see cref="HubAuthorityMode.RemoteReadOnly"/> visitor mode.
    /// </summary>
    public sealed class HubEditorViewState
    {
        public string RoomBindingId { get; }
        public bool IsReadOnly { get; }
        public int PlacedCount { get; }
        public int MaxPlacementCount { get; }
        public int BudgetUsed { get; }
        public int MaxComplexityBudget { get; }
        public uint Revision { get; }
        public HubFestivalOverlayMode FestivalOverlayMode { get; }
        public string ActiveFestivalId { get; }
        public HubEditorTargetKind TargetKind { get; }
        public bool HasSelectedSlot { get; }
        public HubEditorSlotSummary SelectedSlot { get; }
        public IReadOnlyList<HubEditorSlotSummary> AllSlots { get; }
        public bool HasSelectedZone { get; }
        public HubEditorZoneSummary SelectedZone { get; }
        public IReadOnlyList<HubEditorZoneSummary> AllZones { get; }
        public IReadOnlyList<HubEditorZonePlacementSummary> ZonePlacements { get; }
        public DecorationPlacement SelectedPlacement { get; }
        public HubVec3 GridCursorPosition { get; }
        public HubVec3 GridCursorEuler { get; }
        public HubVec3 GridCursorFootprint { get; }
        public PlacementValidationResult GridCursorValidation { get; }
        public bool HasMovePreview { get; }
        public HubVec3 MovePreviewPosition { get; }
        public HubVec3 MovePreviewEuler { get; }
        public HubVec3 MovePreviewFootprint { get; }
        public bool MovePreviewValid { get; }
        public bool GridVisible { get; }
        public IReadOnlyList<string> Categories { get; }
        public int SelectedCategoryIndex { get; }
        public IReadOnlyList<HubEditorCatalogItemView> VisibleItems { get; }
        public IReadOnlyList<HubEditorPresetView> Presets { get; }
        public IReadOnlyList<HubEditorQuickAction> QuickActions { get; }
        public string HoveredDecorationId { get; }
        public bool IsOverviewCameraMode { get; }
        public bool FilterIncompatibleItems { get; }
        public string HostDisplayName { get; }
        public bool CanVisitorCopyLayout { get; }
        public bool CanNudgePrimary { get; }
        public bool CanNudgeSecondary { get; }
        public bool CanNudgeVertical { get; }
        public bool CanRotate { get; }
        public string SecondaryAxisNegLabel { get; }
        public string SecondaryAxisPosLabel { get; }
        public string CoordinateReadout { get; }
        public bool CanFlip { get; }
        public bool CanCycleVariant { get; }
        public bool CanRemove { get; }
        public bool CanUndo { get; }
        public bool CanRedo { get; }
        public bool CanChangeFestivalMode { get; }
        public bool CanCommit { get; }
        public string ToastMessage { get; }

        public HubEditorViewState(
            string roomBindingId,
            bool isReadOnly,
            int placedCount,
            int maxPlacementCount,
            int budgetUsed,
            int maxComplexityBudget,
            uint revision,
            HubFestivalOverlayMode festivalOverlayMode,
            bool hasSelectedSlot,
            HubEditorSlotSummary selectedSlot,
            IReadOnlyList<string> categories,
            int selectedCategoryIndex,
            IReadOnlyList<HubEditorCatalogItemView> visibleItems,
            IReadOnlyList<HubEditorQuickAction> quickActions,
            bool canFlip,
            bool canCycleVariant,
            bool canRemove,
            bool canUndo,
            bool canRedo,
            bool canChangeFestivalMode,
            bool canCommit,
            string toastMessage,
            IReadOnlyList<HubEditorSlotSummary> allSlots = null,
            IReadOnlyList<HubEditorPresetView> presets = null,
            string hoveredDecorationId = "",
            string activeFestivalId = "",
            bool isOverviewCameraMode = false,
            bool filterIncompatibleItems = true,
            string hostDisplayName = "",
            bool canVisitorCopyLayout = false,
            HubEditorTargetKind targetKind = HubEditorTargetKind.Slot,
            bool hasSelectedZone = false,
            HubEditorZoneSummary selectedZone = default,
            IReadOnlyList<HubEditorZoneSummary> allZones = null,
            IReadOnlyList<HubEditorZonePlacementSummary> zonePlacements = null,
            DecorationPlacement selectedPlacement = null,
            HubVec3 gridCursorPosition = default,
            HubVec3 gridCursorEuler = default,
            HubVec3 gridCursorFootprint = default,
            PlacementValidationResult? gridCursorValidation = null,
            bool hasMovePreview = false,
            HubVec3 movePreviewPosition = default,
            HubVec3 movePreviewEuler = default,
            HubVec3 movePreviewFootprint = default,
            bool movePreviewValid = true,
            bool gridVisible = false,
            bool canNudgePrimary = false,
            bool canNudgeSecondary = false,
            bool canNudgeVertical = false,
            bool canRotate = false,
            string secondaryAxisNegLabel = "前 Z-",
            string secondaryAxisPosLabel = "后 Z+",
            string coordinateReadout = "")
        {
            RoomBindingId = roomBindingId ?? string.Empty;
            IsReadOnly = isReadOnly;
            PlacedCount = placedCount;
            MaxPlacementCount = maxPlacementCount;
            BudgetUsed = budgetUsed;
            MaxComplexityBudget = maxComplexityBudget;
            Revision = revision;
            FestivalOverlayMode = festivalOverlayMode;
            ActiveFestivalId = activeFestivalId ?? string.Empty;
            TargetKind = targetKind;
            HasSelectedSlot = hasSelectedSlot;
            SelectedSlot = selectedSlot;
            AllSlots = allSlots ?? Array.Empty<HubEditorSlotSummary>();
            HasSelectedZone = hasSelectedZone;
            SelectedZone = selectedZone;
            AllZones = allZones ?? Array.Empty<HubEditorZoneSummary>();
            ZonePlacements = zonePlacements ?? Array.Empty<HubEditorZonePlacementSummary>();
            SelectedPlacement = selectedPlacement;
            GridCursorPosition = gridCursorPosition;
            GridCursorEuler = gridCursorEuler;
            GridCursorFootprint = gridCursorFootprint;
            GridCursorValidation = gridCursorValidation ?? PlacementValidationResult.Valid;
            HasMovePreview = hasMovePreview;
            MovePreviewPosition = movePreviewPosition;
            MovePreviewEuler = movePreviewEuler;
            MovePreviewFootprint = movePreviewFootprint;
            MovePreviewValid = movePreviewValid;
            GridVisible = gridVisible;
            Categories = categories ?? Array.Empty<string>();
            SelectedCategoryIndex = selectedCategoryIndex;
            VisibleItems = visibleItems ?? Array.Empty<HubEditorCatalogItemView>();
            Presets = presets ?? Array.Empty<HubEditorPresetView>();
            QuickActions = quickActions ?? Array.Empty<HubEditorQuickAction>();
            HoveredDecorationId = hoveredDecorationId ?? string.Empty;
            IsOverviewCameraMode = isOverviewCameraMode;
            FilterIncompatibleItems = filterIncompatibleItems;
            HostDisplayName = hostDisplayName ?? string.Empty;
            CanVisitorCopyLayout = canVisitorCopyLayout;
            CanNudgePrimary = canNudgePrimary;
            CanNudgeSecondary = canNudgeSecondary;
            CanNudgeVertical = canNudgeVertical;
            CanRotate = canRotate;
            SecondaryAxisNegLabel = secondaryAxisNegLabel ?? string.Empty;
            SecondaryAxisPosLabel = secondaryAxisPosLabel ?? string.Empty;
            CoordinateReadout = coordinateReadout ?? string.Empty;
            CanFlip = canFlip;
            CanCycleVariant = canCycleVariant;
            CanRemove = canRemove;
            CanUndo = canUndo;
            CanRedo = canRedo;
            CanChangeFestivalMode = canChangeFestivalMode;
            CanCommit = canCommit;
            ToastMessage = toastMessage ?? string.Empty;
        }
    }

    /// <summary>
    /// Headless, pure-C# ViewModel driving all hub decoration editing interactions across 2D, 2.5D, and 3D games.
    /// Supports named Slots, planar/volumetric Grid Zones (FloorXZ / WallXY / WallZY / Volume3D),
    /// live collision validation, directional &amp; depth nudging, rotation, presets, Undo/Redo, and fail-closed
    /// <see cref="HubAuthorityMode.RemoteReadOnly"/> enforcement at the command layer.
    /// </summary>
    public sealed class HubDecorationEditorViewModel
    {
        private readonly HubRoomDescriptor _room;
        private readonly HubEditSession _editSession;
        private readonly HubDecorationCatalog _catalog;
        private readonly IDecorationOwnershipProvider _ownership;
        private readonly Func<ResolvedHubComposition> _compositionReader;
        private readonly Action<HubEditSession> _onCommit;
        private readonly Action<bool> _onRequestClose;
        private readonly Func<string> _hostDisplayNameReader;
        private readonly Action _onVisitorCopyLayout;
        private readonly List<string> _allCategories = new List<string>();
        private readonly List<HubEditorQuickAction> _quickActions = new List<HubEditorQuickAction>();
        private readonly List<HubEditorPresetSlot> _presetSlots = new List<HubEditorPresetSlot>();
        private readonly string _allCategoryLabel;

        private HubEditorTargetKind _targetKind = HubEditorTargetKind.Slot;
        private int _selectedSlotIndex;
        private int _selectedZoneIndex;
        private string _selectedPlacementId = string.Empty;
        private HubVec3 _gridCursorPosition;
        private HubVec3 _gridCursorEuler;
        private bool _hasMovePreview;
        private HubVec3 _movePreviewPosition;
        private HubVec3 _movePreviewEuler;
        private HubVec3 _movePreviewFootprint;
        private bool _movePreviewValid = true;
        private bool _gridVisible;
        private int _selectedCategoryIndex;
        private string _hoveredDecorationId = string.Empty;
        private bool _isOverviewCameraMode;
        private bool _filterIncompatibleItems;
        private string _toastMessage = string.Empty;
        private HubEditorViewState _state;

        public HubEditorViewState State => _state;
        public HubRoomDescriptor Room => _room;
        public HubEditSession EditSession => _editSession;
        public HubDecorationCatalog Catalog => _catalog;
        public HubEditorTargetKind TargetKind => _targetKind;
        public int SelectedSlotIndex => _selectedSlotIndex;
        public int SelectedZoneIndex => _selectedZoneIndex;
        public string SelectedSlotId => _room != null && _selectedSlotIndex >= 0 && _selectedSlotIndex < _room.Slots.Count
            ? _room.Slots[_selectedSlotIndex].SlotId
            : string.Empty;
        public string SelectedZoneId => _room != null && _selectedZoneIndex >= 0 && _selectedZoneIndex < _room.Zones.Count
            ? _room.Zones[_selectedZoneIndex].ZoneId
            : string.Empty;
        public string SelectedPlacementId => _selectedPlacementId;

        public event Action<HubEditorViewState> OnStateChanged;

        public HubDecorationEditorViewModel(
            HubRoomDescriptor room,
            HubEditSession editSession,
            HubDecorationCatalog catalog,
            IDecorationOwnershipProvider ownership,
            Func<ResolvedHubComposition> compositionReader = null,
            Action<HubEditSession> onCommit = null,
            Action<bool> onRequestClose = null,
            IReadOnlyList<HubEditorQuickAction> quickActions = null,
            string allCategoryLabel = "全部",
            IReadOnlyList<string> explicitCategories = null,
            bool filterIncompatibleItems = true,
            IReadOnlyList<HubEditorPresetSlot> presetSlots = null,
            Func<string> hostDisplayNameReader = null,
            Action onVisitorCopyLayout = null)
        {
            _room = room ?? throw new ArgumentNullException(nameof(room));
            _editSession = editSession ?? throw new ArgumentNullException(nameof(editSession));
            _catalog = catalog ?? new HubDecorationCatalog(Array.Empty<DecorationSpec>());
            _ownership = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            _compositionReader = compositionReader;
            _onCommit = onCommit;
            _onRequestClose = onRequestClose;
            _hostDisplayNameReader = hostDisplayNameReader;
            _onVisitorCopyLayout = onVisitorCopyLayout;
            _filterIncompatibleItems = filterIncompatibleItems;
            _allCategoryLabel = string.IsNullOrWhiteSpace(allCategoryLabel) ? "全部" : allCategoryLabel.Trim();

            BuildBaseCategories(explicitCategories);
            if (quickActions != null)
            {
                for (int i = 0; i < quickActions.Count; i++)
                {
                    if (quickActions[i] != null)
                        _quickActions.Add(quickActions[i]);
                }
            }

            if (presetSlots != null)
            {
                for (int i = 0; i < presetSlots.Count; i++)
                {
                    if (presetSlots[i] != null)
                        _presetSlots.Add(presetSlots[i]);
                }
            }

            _selectedSlotIndex = FindFirstPersonalSlotIndex();
            _gridVisible = _room.Zones.Count > 0;
            if (_room.Zones.Count > 0)
                _gridCursorPosition = ComputeDefaultCursorForZone(_room.Zones[0]);

            InitializeDefaultTargetFromLayout();
            RebuildState(notify: false);
        }

        private void InitializeDefaultTargetFromLayout()
        {
            if (_room.Zones.Count == 0)
            {
                _targetKind = HubEditorTargetKind.Slot;
                return;
            }

            bool hasAnyPersonalSlot = HasAnyPersonalSlotDescriptor();
            _editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out HubRoomLayout roomLayout);

            int zoneCount = 0;
            int slotCount = 0;
            DecorationPlacement firstZonePlacement = null;
            if (roomLayout != null)
            {
                for (int i = 0; i < roomLayout.Placements.Count; i++)
                {
                    var p = roomLayout.Placements[i];
                    if (p.Kind == HubPlacementKind.Zone)
                    {
                        zoneCount++;
                        if (firstZonePlacement == null) firstZonePlacement = p;
                    }
                    else if (p.Kind == HubPlacementKind.Slot)
                    {
                        slotCount++;
                    }
                }
            }

            if (!hasAnyPersonalSlot || (zoneCount > 0 && slotCount == 0))
            {
                _targetKind = HubEditorTargetKind.Zone;
                if (firstZonePlacement != null && TryFindZoneIndex(firstZonePlacement.TargetId, out int zIdx))
                {
                    _selectedZoneIndex = zIdx;
                    _selectedPlacementId = firstZonePlacement.PlacementId;
                    _gridCursorPosition = firstZonePlacement.LocalPose.Position;
                    _gridCursorEuler = firstZonePlacement.LocalPose.EulerAngles;
                }
                else
                {
                    _selectedZoneIndex = 0;
                    _selectedPlacementId = string.Empty;
                    _gridCursorPosition = ComputeDefaultCursorForZone(_room.Zones[0]);
                    _gridCursorEuler = HubVec3.Zero;
                }
            }
            else
            {
                _targetKind = HubEditorTargetKind.Slot;
            }
        }

        public void Refresh(string toastOverride = null)
        {
            if (toastOverride != null)
                _toastMessage = toastOverride;
            RebuildState(notify: true);
        }

        public void SelectSlotByIndex(int index)
        {
            if (_room.Slots.Count == 0)
                return;
            int count = _room.Slots.Count;
            _targetKind = HubEditorTargetKind.Slot;
            _selectedSlotIndex = ((index % count) + count) % count;
            _selectedPlacementId = string.Empty;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _isOverviewCameraMode = false;
            RebuildState(notify: true);
        }

        public bool SelectSlotById(string slotId)
        {
            if (string.IsNullOrWhiteSpace(slotId) || _room.Slots.Count == 0)
                return false;
            string trimmed = slotId.Trim();
            for (int i = 0; i < _room.Slots.Count; i++)
            {
                if (string.Equals(_room.Slots[i].SlotId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    SelectSlotByIndex(i);
                    return true;
                }
            }
            return false;
        }

        public void SelectZoneByIndex(int index, HubVec3? initialCursor = null)
        {
            if (_room.Zones.Count == 0)
                return;
            int count = _room.Zones.Count;
            _selectedZoneIndex = ((index % count) + count) % count;
            var zone = _room.Zones[_selectedZoneIndex];

            _targetKind = HubEditorTargetKind.Zone;
            _gridVisible = true;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _isOverviewCameraMode = false;
            _selectedCategoryIndex = 0;

            if (initialCursor.HasValue)
            {
                _selectedPlacementId = string.Empty;
                _gridCursorPosition = ClampAndSnapToZone(zone, initialCursor.Value);
                _gridCursorEuler = HubVec3.Zero;
            }
            else
            {
                // Auto-focus first placed item in this zone if any, else snapped center cell
                DecorationPlacement firstInZone = FindFirstPlacementInZone(zone.ZoneId);
                if (firstInZone != null)
                {
                    _selectedPlacementId = firstInZone.PlacementId;
                    _gridCursorPosition = firstInZone.LocalPose.Position;
                    _gridCursorEuler = firstInZone.LocalPose.EulerAngles;
                }
                else
                {
                    _selectedPlacementId = string.Empty;
                    _gridCursorPosition = ComputeDefaultCursorForZone(zone);
                    _gridCursorEuler = HubVec3.Zero;
                }
            }

            RebuildState(notify: true);
        }

        public bool SelectZoneById(string zoneId, HubVec3? initialCursor = null)
        {
            if (!TryFindZoneIndex(zoneId, out int idx))
                return false;
            SelectZoneByIndex(idx, initialCursor);
            return true;
        }

        public bool SelectPlacementById(string placementId)
        {
            if (string.IsNullOrWhiteSpace(placementId))
                return false;

            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return false;

            var p = roomLayout.FindByPlacementId(placementId);
            if (p == null)
                return false;

            if (p.Kind == HubPlacementKind.Slot)
                return SelectSlotById(p.TargetId);

            if (p.Kind == HubPlacementKind.Zone && TryFindZoneIndex(p.TargetId, out int zIdx))
            {
                _targetKind = HubEditorTargetKind.Zone;
                _selectedZoneIndex = zIdx;
                _selectedPlacementId = p.PlacementId;
                _gridCursorPosition = p.LocalPose.Position;
                _gridCursorEuler = p.LocalPose.EulerAngles;
                _gridVisible = true;
                _hoveredDecorationId = string.Empty;
                _hasMovePreview = false;
                _isOverviewCameraMode = false;
                RebuildState(notify: true);
                return true;
            }

            return false;
        }

        public bool SetGridCursor(string zoneId, HubVec3 localPosition, bool clearSelectedPlacement = true)
        {
            if (!TryFindZoneIndex(zoneId, out int zIdx))
                return false;

            var zone = _room.Zones[zIdx];
            _targetKind = HubEditorTargetKind.Zone;
            _selectedZoneIndex = zIdx;
            _gridVisible = true;
            _gridCursorPosition = ClampAndSnapToZone(zone, localPosition);
            if (clearSelectedPlacement)
            {
                _selectedPlacementId = string.Empty;
                _gridCursorEuler = HubVec3.Zero;
            }
            _hasMovePreview = false;
            _isOverviewCameraMode = false;
            RebuildState(notify: true);
            return true;
        }

        public void SetGridVisible(bool visible)
        {
            if (_gridVisible == visible) return;
            _gridVisible = visible;
            RebuildState(notify: true);
        }

        public void ToggleGridVisible() => SetGridVisible(!_gridVisible);

        public void SelectNextSlot() => StepTarget(+1);
        public void SelectPreviousSlot() => StepTarget(-1);

        private void StepTarget(int direction)
        {
            if (_targetKind == HubEditorTargetKind.Zone && _room.Zones.Count > 0)
            {
                // Cycle through all placed zone items in the room; if none placed, cycle zones.
                var zoneItems = CollectAllZonePlacementsFromDocument();
                if (zoneItems.Count > 0)
                {
                    int curIdx = -1;
                    for (int i = 0; i < zoneItems.Count; i++)
                    {
                        if (string.Equals(zoneItems[i].PlacementId, _selectedPlacementId, StringComparison.OrdinalIgnoreCase))
                        {
                            curIdx = i;
                            break;
                        }
                    }

                    int nextIdx = curIdx < 0
                        ? (direction >= 0 ? 0 : zoneItems.Count - 1)
                        : (((curIdx + direction) % zoneItems.Count) + zoneItems.Count) % zoneItems.Count;
                    SelectPlacementById(zoneItems[nextIdx].PlacementId);
                    return;
                }

                SelectZoneByIndex(_selectedZoneIndex + direction);
                return;
            }

            int count = _room.Slots.Count;
            if (count == 0) return;

            for (int step = 1; step <= count; step++)
            {
                int candidate = (((_selectedSlotIndex + direction * step) % count) + count) % count;
                if (!IsDedicatedFestivalSlotDescriptor(_room.Slots[candidate]) || step == count)
                {
                    SelectSlotByIndex(candidate);
                    return;
                }
            }
        }

        public void SelectCategory(int categoryIndex)
        {
            var cats = _state?.Categories ?? _allCategories;
            if (cats.Count == 0)
                return;
            _selectedCategoryIndex = Math.Max(0, Math.Min(categoryIndex, cats.Count - 1));
            _hoveredDecorationId = string.Empty;
            RebuildState(notify: true);
        }

        public void HoverDecoration(string decorationId)
        {
            string normalized = (decorationId ?? string.Empty).Trim();
            if (string.Equals(_hoveredDecorationId, normalized, StringComparison.OrdinalIgnoreCase))
                return;
            _hoveredDecorationId = normalized;
            _hasMovePreview = false;
            RebuildState(notify: true);
        }

        public void ClearHoverDecoration()
        {
            if (string.IsNullOrEmpty(_hoveredDecorationId))
                return;
            _hoveredDecorationId = string.Empty;
            RebuildState(notify: true);
        }

        public void SetOverviewCameraMode(bool overview)
        {
            if (_isOverviewCameraMode == overview)
                return;
            _isOverviewCameraMode = overview;
            RebuildState(notify: true);
        }

        public void ToggleOverviewCameraMode() => SetOverviewCameraMode(!_isOverviewCameraMode);

        public void SetFilterIncompatibleItems(bool filter)
        {
            if (_filterIncompatibleItems == filter)
                return;
            _filterIncompatibleItems = filter;
            _selectedCategoryIndex = 0;
            RebuildState(notify: true);
        }

        public PlacementValidationResult PlaceInActiveTarget(string decorationId)
        {
            if (_targetKind == HubEditorTargetKind.Zone)
                return PlaceInActiveZone(decorationId);
            return PlaceInSelectedSlot(decorationId);
        }

        public PlacementValidationResult PlaceInSelectedSlot(string decorationId)
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "RemoteReadOnly");
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            if (string.IsNullOrEmpty(SelectedSlotId))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var result = _editSession.TryPlace(
                _room.RoomBindingId,
                HubPlacementKind.Slot,
                SelectedSlotId,
                decorationId,
                HubLocalPose.Identity,
                out _,
                replaceOccupiedSlot: true);

            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            string title = ResolveSpecTitle(decorationId);
            Refresh(result.IsValid ? $"已摆放：{title}" : $"无法摆放：{TranslateFailure(result.Reason)}");
            return result;
        }

        public PlacementValidationResult PlaceInActiveZone(string decorationId)
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "RemoteReadOnly");
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            if (!TryGetActiveZone(out HubZoneDescriptor zone))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement selectedZonePlacement = GetSelectedZonePlacement();
            string title = ResolveSpecTitle(decorationId);
            var pose = new HubLocalPose(_gridCursorPosition, _gridCursorEuler, HubVec3.One);

            PlacementValidationResult result;
            DecorationPlacement placed;
            if (selectedZonePlacement != null &&
                string.Equals(selectedZonePlacement.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(selectedZonePlacement.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                {
                    _hoveredDecorationId = string.Empty;
                    _hasMovePreview = false;
                    Refresh($"当前网格已摆放：{title}");
                    return PlacementValidationResult.Valid;
                }

                result = _editSession.TryReplacePlacement(
                    _room.RoomBindingId,
                    selectedZonePlacement.PlacementId,
                    decorationId,
                    new HubLocalPose(selectedZonePlacement.LocalPose.Position, selectedZonePlacement.LocalPose.EulerAngles, HubVec3.One, selectedZonePlacement.LocalPose.FlipX),
                    out placed);
            }
            else
            {
                result = _editSession.TryPlace(
                    _room.RoomBindingId,
                    HubPlacementKind.Zone,
                    zone.ZoneId,
                    decorationId,
                    pose,
                    out placed);
            }

            _hoveredDecorationId = string.Empty;
            if (result.IsValid && placed != null)
            {
                _selectedPlacementId = placed.PlacementId;
                _gridCursorPosition = placed.LocalPose.Position;
                _gridCursorEuler = placed.LocalPose.EulerAngles;
                _hasMovePreview = false;
                Refresh($"已摆放：{title} · {FormatCoordinates(zone.Orientation, placed.LocalPose.Position)}");
            }
            else
            {
                _hasMovePreview = true;
                _movePreviewPosition = zone.SnapPosition(pose.Position);
                _movePreviewEuler = pose.EulerAngles;
                _movePreviewFootprint = _catalog.TryGet(decorationId, out var failSpec) ? failSpec.FootprintSize : HubVec3.One;
                _movePreviewValid = false;
                Refresh($"无法摆放：{TranslateFailure(result.Reason)}");
            }
            return result;
        }

        public PlacementValidationResult MoveSelectedByGridDelta(int stepPrimary, int stepSecondary, int stepVertical = 0)
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            if (_targetKind != HubEditorTargetKind.Zone || !TryGetActiveZone(out HubZoneDescriptor zone))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            float step = zone.GridCellSize > 0.01f ? zone.GridCellSize : 0.5f;
            HubVec3 delta = zone.Orientation switch
            {
                HubZoneOrientation.FloorXZ => new HubVec3(stepPrimary * step, 0f, stepSecondary * step),
                HubZoneOrientation.WallXY => new HubVec3(stepPrimary * step, stepSecondary * step, 0f),
                HubZoneOrientation.WallZY => new HubVec3(0f, stepSecondary * step, stepPrimary * step),
                _ => new HubVec3(stepPrimary * step, stepVertical * step, stepSecondary * step)
            };

            DecorationPlacement selected = GetSelectedZonePlacement();
            if (selected == null)
            {
                // Move empty placement cursor across the grid
                _gridCursorPosition = ClampAndSnapToZone(zone, _gridCursorPosition + delta);
                _hasMovePreview = false;
                Refresh($"网格光标 · {FormatCoordinates(zone.Orientation, _gridCursorPosition)}");
                return PlacementValidationResult.Valid;
            }

            HubVec3 desired = selected.LocalPose.Position + delta;
            return MoveSelectedToZonePosition(zone.ZoneId, desired);
        }

        public PlacementValidationResult MoveSelectedToZonePosition(string zoneId, HubVec3 localPosition)
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            if (!TryFindZoneIndex(zoneId, out int zIdx))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var zone = _room.Zones[zIdx];
            DecorationPlacement selected = GetSelectedZonePlacement();
            if (selected == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            HubVec3 snapped = zone.SnapPosition(localPosition);
            if (string.Equals(selected.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase) &&
                selected.LocalPose.Position.ApproxEquals(snapped, 0.002f))
            {
                _hasMovePreview = false;
                RebuildState(notify: true);
                return PlacementValidationResult.Valid;
            }

            HubLocalPose targetPose = selected.LocalPose.WithPosition(snapped);
            var result = _editSession.TryMoveOrRetarget(
                _room.RoomBindingId,
                selected.PlacementId,
                HubPlacementKind.Zone,
                zone.ZoneId,
                targetPose);

            if (result.IsValid)
            {
                _selectedZoneIndex = zIdx;
                _gridCursorPosition = snapped;
                _hasMovePreview = false;
                Refresh($"已移动 · {FormatCoordinates(zone.Orientation, snapped)}");
            }
            else
            {
                _hasMovePreview = true;
                _movePreviewPosition = snapped;
                _movePreviewEuler = selected.LocalPose.EulerAngles;
                _movePreviewFootprint = _catalog.TryGet(selected.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                _movePreviewValid = false;
                Refresh($"无法移动：{TranslateFailure(result.Reason)}");
            }
            return result;
        }

        public PlacementValidationResult RotateSelectedStep()
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            HubRotationMode rotMode = HubRotationMode.Locked;
            if (_targetKind == HubEditorTargetKind.Zone && TryGetActiveZone(out var zone))
                rotMode = zone.RotationMode;
            else if (_targetKind == HubEditorTargetKind.Slot && _room.TryGetSlot(SelectedSlotId, out var slot))
                rotMode = slot.RotationMode;

            if (rotMode == HubRotationMode.Locked)
            {
                var locked = PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed);
                Refresh(TranslateFailure(locked.Reason));
                return locked;
            }

            DecorationPlacement selected = GetActiveSelectedPlacement();
            if (selected == null)
            {
                _gridCursorEuler = StepEuler(rotMode, _gridCursorEuler);
                _hasMovePreview = false;
                Refresh($"预设旋转：{(int)Math.Round(rotMode == HubRotationMode.Step90RollZ || rotMode == HubRotationMode.FreeRollZ ? _gridCursorEuler.Z : _gridCursorEuler.Y)}°");
                return PlacementValidationResult.Valid;
            }

            HubVec3 nextEuler = StepEuler(rotMode, selected.LocalPose.EulerAngles);
            HubLocalPose nextPose = selected.LocalPose.WithEulerAngles(nextEuler);
            var result = _editSession.TryMoveOrRetarget(
                _room.RoomBindingId,
                selected.PlacementId,
                selected.Kind,
                selected.TargetId,
                nextPose,
                selected.ParentPlacementId,
                replaceOccupiedSlot: false);

            if (result.IsValid)
            {
                _gridCursorEuler = nextEuler;
                _hasMovePreview = false;
                float deg = (rotMode == HubRotationMode.Step90RollZ || rotMode == HubRotationMode.FreeRollZ) ? nextEuler.Z : nextEuler.Y;
                Refresh($"已旋转至 {(int)Math.Round(deg)}°");
            }
            else
            {
                _hasMovePreview = true;
                _movePreviewPosition = selected.LocalPose.Position;
                _movePreviewEuler = nextEuler;
                _movePreviewFootprint = _catalog.TryGet(selected.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                _movePreviewValid = false;
                Refresh($"无法旋转：{TranslateFailure(result.Reason)}");
            }
            return result;
        }

        public PlacementValidationResult FlipSelected()
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            var occ = GetActiveSelectedPlacement();
            if (occ == null) return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var result = _editSession.TryFlipX(_room.RoomBindingId, occ.PlacementId);
            _hasMovePreview = false;
            Refresh(result.IsValid ? "已水平翻转" : TranslateFailure(result.Reason));
            return result;
        }

        public PlacementValidationResult CycleVariantSelected()
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            var occ = GetActiveSelectedPlacement();
            if (occ == null || !_catalog.TryGet(occ.DecorationId, out DecorationSpec spec))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var variants = spec.SupportedVariants;
            if (variants == null || variants.Count <= 1)
            {
                Refresh("暂无其他配色");
                return PlacementValidationResult.Fail(PlacementFailureReason.VariantNotSupported);
            }

            int curIdx = 0;
            for (int i = 0; i < variants.Count; i++)
            {
                if (string.Equals(variants[i], occ.VariantId, StringComparison.OrdinalIgnoreCase))
                {
                    curIdx = i;
                    break;
                }
            }

            string nextVariant = variants[(curIdx + 1) % variants.Count];
            var result = _editSession.TrySetVariant(_room.RoomBindingId, occ.PlacementId, nextVariant);
            _hasMovePreview = false;
            Refresh(result.IsValid ? $"配色已切换：{TranslateVariantLabel(nextVariant)}" : TranslateFailure(result.Reason));
            return result;
        }

        public PlacementValidationResult RemoveSelected()
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            var occ = GetActiveSelectedPlacement();
            if (occ == null) return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            HubVec3 removedPos = occ.LocalPose.Position;
            bool wasZone = occ.Kind == HubPlacementKind.Zone;
            var result = _editSession.TryRemove(_room.RoomBindingId, occ.PlacementId);
            if (result.IsValid && wasZone)
            {
                _selectedPlacementId = string.Empty;
                _gridCursorPosition = removedPos;
                _gridCursorEuler = HubVec3.Zero;
            }
            _hasMovePreview = false;
            Refresh(result.IsValid ? "已收起当前装饰" : TranslateFailure(result.Reason));
            return result;
        }

        public bool Undo()
        {
            if (_editSession.IsReadOnly || !_editSession.Undo())
                return false;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            Refresh("已撤销");
            return true;
        }

        public bool Redo()
        {
            if (_editSession.IsReadOnly || !_editSession.Redo())
                return false;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            Refresh("已重做");
            return true;
        }

        public PlacementValidationResult CycleFestivalOverlayMode()
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            var cur = _editSession.WorkingDocument.FestivalOverlayMode;
            var next = cur switch
            {
                HubFestivalOverlayMode.BlendWithPolicy => HubFestivalOverlayMode.AtmosphereOnly,
                HubFestivalOverlayMode.AtmosphereOnly => HubFestivalOverlayMode.Off,
                _ => HubFestivalOverlayMode.BlendWithPolicy
            };

            var result = _editSession.TrySetFestivalOverlayMode(next);
            string label = next switch
            {
                HubFestivalOverlayMode.AtmosphereOnly => "仅保留节日氛围",
                HubFestivalOverlayMode.Off => "已关闭节日装扮",
                _ => "已开启节日装扮"
            };
            Refresh(result.IsValid ? label : TranslateFailure(result.Reason));
            return result;
        }

        public bool SelectPreset(string presetId)
        {
            if (_editSession.IsReadOnly)
            {
                Refresh("参观模式下无法修改布局");
                return false;
            }

            if (string.IsNullOrWhiteSpace(presetId))
                return false;

            string trimmed = presetId.Trim();
            HubEditorPresetSlot slotDef = null;
            for (int i = 0; i < _presetSlots.Count; i++)
            {
                if (string.Equals(_presetSlots[i].PresetId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    slotDef = _presetSlots[i];
                    break;
                }
            }

            if (slotDef != null && slotDef.CustomApply != null)
            {
                string prevActive = _editSession.WorkingDocument.ActivePresetId;
                if (!string.IsNullOrWhiteSpace(prevActive) && !string.Equals(prevActive, trimmed, StringComparison.OrdinalIgnoreCase))
                    _editSession.TrySavePreset(prevActive, ResolvePresetDisplayName(prevActive));

                if (_editSession.WorkingDocument.Presets.ContainsKey(trimmed))
                {
                    _editSession.TryApplyPreset(trimmed);
                }
                else
                {
                    slotDef.CustomApply(_editSession);
                    _editSession.TrySavePreset(trimmed, slotDef.DisplayName);
                }

                _hoveredDecorationId = string.Empty;
                _hasMovePreview = false;
                RealignSelectionAfterPresetSwitch();
                Refresh($"已切换至{slotDef.DisplayName}");
                return true;
            }

            if (_editSession.WorkingDocument.Presets.ContainsKey(trimmed))
            {
                var applied = _editSession.TryApplyPreset(trimmed);
                if (applied.IsValid)
                {
                    _hoveredDecorationId = string.Empty;
                    _hasMovePreview = false;
                    RealignSelectionAfterPresetSwitch();
                    Refresh($"已切换至{ResolvePresetDisplayName(trimmed)}");
                    return true;
                }
                return false;
            }

            var saved = _editSession.TrySavePreset(trimmed, ResolvePresetDisplayName(trimmed));
            if (saved.IsValid)
            {
                Refresh($"已保存至{ResolvePresetDisplayName(trimmed)}");
                return true;
            }
            return false;
        }

        private void RealignSelectionAfterPresetSwitch()
        {
            if (_targetKind != HubEditorTargetKind.Zone || !TryGetActiveZone(out var zone))
                return;
            var first = FindFirstPlacementInZone(zone.ZoneId);
            if (first != null)
            {
                _selectedPlacementId = first.PlacementId;
                _gridCursorPosition = first.LocalPose.Position;
                _gridCursorEuler = first.LocalPose.EulerAngles;
            }
            else
            {
                _selectedPlacementId = string.Empty;
                _gridCursorPosition = ComputeDefaultCursorForZone(zone);
                _gridCursorEuler = HubVec3.Zero;
            }
        }

        public bool ExecuteQuickAction(string actionId)
        {
            for (int i = 0; i < _quickActions.Count; i++)
            {
                var act = _quickActions[i];
                if (!string.Equals(act.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (act.RequiresWriteAuthority && _editSession.IsReadOnly)
                {
                    Refresh("参观模式下无法修改布局");
                    return false;
                }
                act.Invoke?.Invoke();
                return true;
            }
            return false;
        }

        public bool ExecuteVisitorCopyLayout()
        {
            if (!_editSession.IsReadOnly || _onVisitorCopyLayout == null)
                return false;
            _onVisitorCopyLayout();
            Refresh("已复制房主布局参考");
            return true;
        }

        public bool CommitAndClose()
        {
            if (_editSession.IsReadOnly)
            {
                Refresh("参观模式下无法保存");
                return false;
            }

            if (_onCommit != null)
                _onCommit(_editSession);
            else
                _editSession.TryCommit(out _);

            _onRequestClose?.Invoke(false);
            return true;
        }

        public void CancelAndClose()
        {
            _onRequestClose?.Invoke(true);
        }

        private bool HasAnyPersonalSlotDescriptor()
        {
            for (int i = 0; i < _room.Slots.Count; i++)
            {
                if (!IsDedicatedFestivalSlotDescriptor(_room.Slots[i]))
                    return true;
            }
            return false;
        }

        private int FindFirstPersonalSlotIndex()
        {
            if (_room.Slots.Count == 0) return 0;
            for (int i = 0; i < _room.Slots.Count; i++)
            {
                if (!IsDedicatedFestivalSlotDescriptor(_room.Slots[i]))
                    return i;
            }
            return 0;
        }

        private bool TryFindZoneIndex(string zoneId, out int index)
        {
            index = -1;
            if (string.IsNullOrWhiteSpace(zoneId) || _room.Zones.Count == 0)
                return false;
            string trimmed = zoneId.Trim();
            for (int i = 0; i < _room.Zones.Count; i++)
            {
                if (string.Equals(_room.Zones[i].ZoneId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    return true;
                }
            }
            return false;
        }

        private bool TryGetActiveZone(out HubZoneDescriptor zone)
        {
            if (_room.Zones.Count > 0 && _selectedZoneIndex >= 0 && _selectedZoneIndex < _room.Zones.Count)
            {
                zone = _room.Zones[_selectedZoneIndex];
                return true;
            }
            zone = null;
            return false;
        }

        private DecorationPlacement FindFirstPlacementInZone(string zoneId)
        {
            if (string.IsNullOrWhiteSpace(zoneId)) return null;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return null;
            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                var p = roomLayout.Placements[i];
                if (p.Kind == HubPlacementKind.Zone && string.Equals(p.TargetId, zoneId, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }

        private List<DecorationPlacement> CollectAllZonePlacementsFromDocument()
        {
            var list = new List<DecorationPlacement>();
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return list;
            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                if (roomLayout.Placements[i].Kind == HubPlacementKind.Zone)
                    list.Add(roomLayout.Placements[i]);
            }
            return list;
        }

        private DecorationPlacement GetSelectedZonePlacement()
        {
            if (string.IsNullOrEmpty(_selectedPlacementId))
                return null;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return null;
            var p = roomLayout.FindByPlacementId(_selectedPlacementId);
            return p != null && p.Kind == HubPlacementKind.Zone ? p : null;
        }

        private DecorationPlacement GetCurrentSlotOccupant()
        {
            if (string.IsNullOrEmpty(SelectedSlotId))
                return null;
            return _editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout)
                ? roomLayout.FindInSlot(SelectedSlotId)
                : null;
        }

        private DecorationPlacement GetActiveSelectedPlacement()
        {
            if (_targetKind == HubEditorTargetKind.Zone)
                return GetSelectedZonePlacement();
            return GetCurrentSlotOccupant();
        }

        private static HubVec3 ComputeDefaultCursorForZone(HubZoneDescriptor zone)
        {
            HubVec3 center = zone.Bounds.Center;
            return ClampAndSnapToZone(zone, center);
        }

        private static HubVec3 ClampAndSnapToZone(HubZoneDescriptor zone, HubVec3 raw)
        {
            HubVec3 clamped = HubVec3.Clamp(raw, zone.Bounds.Min, zone.Bounds.Max);
            HubVec3 snapped = zone.SnapPosition(clamped);
            return HubVec3.Clamp(snapped, zone.Bounds.Min, zone.Bounds.Max);
        }

        private static HubVec3 StepEuler(HubRotationMode mode, HubVec3 current)
        {
            return mode switch
            {
                HubRotationMode.Step90Yaw => new HubVec3(0f, Wrap360(current.Y + 90f), 0f),
                HubRotationMode.Step45Yaw => new HubVec3(0f, Wrap360(current.Y + 45f), 0f),
                HubRotationMode.FreeYaw => new HubVec3(0f, Wrap360(current.Y + 90f), 0f),
                HubRotationMode.Step90RollZ => new HubVec3(0f, 0f, Wrap360(current.Z + 90f)),
                HubRotationMode.FreeRollZ => new HubVec3(0f, 0f, Wrap360(current.Z + 90f)),
                HubRotationMode.Free3D => new HubVec3(current.X, Wrap360(current.Y + 90f), current.Z),
                _ => current
            };
        }

        private static float Wrap360(float angle)
        {
            float m = angle % 360f;
            if (m < 0f) m += 360f;
            return Math.Abs(m - 360f) < 0.01f ? 0f : m;
        }

        private string ResolveSpecTitle(string decorationId)
        {
            return _catalog.TryGet(decorationId, out var spec) && !string.IsNullOrEmpty(spec.DisplayName)
                ? spec.DisplayName
                : (decorationId ?? string.Empty);
        }

        private static bool IsDedicatedFestivalSlotDescriptor(HubSlotDescriptor slot)
        {
            if (slot == null || slot.AllowedTags == null || slot.AllowedTags.Count == 0)
                return false;
            for (int i = 0; i < slot.AllowedTags.Count; i++)
            {
                string t = slot.AllowedTags[i];
                if (string.Equals(t, "festival_scenic", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t, "festival_only", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private string ResolvePresetDisplayName(string presetId)
        {
            for (int i = 0; i < _presetSlots.Count; i++)
            {
                if (string.Equals(_presetSlots[i].PresetId, presetId, StringComparison.OrdinalIgnoreCase))
                    return _presetSlots[i].DisplayName;
            }
            if (_editSession.WorkingDocument.Presets.TryGetValue(presetId, out var p) && !string.IsNullOrEmpty(p.DisplayName))
                return p.DisplayName;
            return presetId;
        }

        private void BuildBaseCategories(IReadOnlyList<string> explicitCategories)
        {
            _allCategories.Clear();
            _allCategories.Add(_allCategoryLabel);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _allCategoryLabel };

            if (explicitCategories != null && explicitCategories.Count > 0)
            {
                for (int i = 0; i < explicitCategories.Count; i++)
                {
                    string c = (explicitCategories[i] ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(c) && seen.Add(c))
                        _allCategories.Add(c);
                }
            }

            var items = _catalog.Definitions;
            for (int i = 0; i < items.Count; i++)
            {
                string c = (items[i].Category ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(c) && seen.Add(c))
                    _allCategories.Add(c);
            }
        }

        private void RebuildState(bool notify)
        {
            bool readOnly = _editSession.IsReadOnly;
            HubLayoutDocument doc = _editSession.WorkingDocument;
            doc.TryGetRoom(_room.RoomBindingId, out HubRoomLayout roomLayout);
            ResolvedHubComposition activeComp = _compositionReader?.Invoke();

            bool mirrorRemoteComp = readOnly && activeComp != null;
            int placedCount = mirrorRemoteComp ? activeComp.Entries.Count : (roomLayout?.Placements.Count ?? 0);
            int budgetUsed = mirrorRemoteComp ? ComputeBudgetUsed(activeComp) : ComputeBudgetUsed(roomLayout);
            HubFestivalOverlayMode activeOverlayMode = mirrorRemoteComp ? activeComp.OverlayMode : doc.FestivalOverlayMode;
            string activeFestivalId = activeComp != null ? activeComp.EffectiveFestivalId : string.Empty;

            // Build summaries for ALL slots
            var allSlots = new List<HubEditorSlotSummary>(_room.Slots.Count);
            for (int i = 0; i < _room.Slots.Count; i++)
                allSlots.Add(BuildSlotSummary(i, _room.Slots[i], roomLayout, activeComp, mirrorRemoteComp));

            bool hasSlot = allSlots.Count > 0;
            int clampedSlotIdx = hasSlot ? Math.Max(0, Math.Min(_selectedSlotIndex, allSlots.Count - 1)) : 0;
            HubSlotDescriptor activeSlotDesc = hasSlot ? _room.Slots[clampedSlotIdx] : null;
            HubEditorSlotSummary slotSummary = hasSlot ? allSlots[clampedSlotIdx] : default;

            // Build summaries for ALL zones & zone placements
            var zoneCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var zonePlacements = BuildZonePlacements(roomLayout, activeComp, mirrorRemoteComp, zoneCounts);

            var allZones = new List<HubEditorZoneSummary>(_room.Zones.Count);
            for (int i = 0; i < _room.Zones.Count; i++)
            {
                var z = _room.Zones[i];
                zoneCounts.TryGetValue(z.ZoneId, out int zCount);
                allZones.Add(new HubEditorZoneSummary(
                    i,
                    _room.Zones.Count,
                    z.ZoneId,
                    z.DisplayName,
                    z.Orientation,
                    z.Bounds,
                    z.GridCellSize,
                    z.RotationMode,
                    z.AllowFlipX,
                    zCount));
            }

            bool hasZone = allZones.Count > 0;
            int clampedZoneIdx = hasZone ? Math.Max(0, Math.Min(_selectedZoneIndex, allZones.Count - 1)) : 0;
            HubZoneDescriptor activeZoneDesc = hasZone ? _room.Zones[clampedZoneIdx] : null;
            HubEditorZoneSummary zoneSummary = hasZone ? allZones[clampedZoneIdx] : default;

            if (_targetKind == HubEditorTargetKind.Zone && !hasZone)
                _targetKind = HubEditorTargetKind.Slot;

            // Resolve unified SelectedPlacement
            DecorationPlacement selectedPlacement = null;
            if (_targetKind == HubEditorTargetKind.Zone)
            {
                if (!mirrorRemoteComp && roomLayout != null && !string.IsNullOrEmpty(_selectedPlacementId))
                {
                    var found = roomLayout.FindByPlacementId(_selectedPlacementId);
                    if (found != null && found.Kind == HubPlacementKind.Zone)
                    {
                        selectedPlacement = found;
                        _gridCursorPosition = found.LocalPose.Position;
                        _gridCursorEuler = found.LocalPose.EulerAngles;
                    }
                    else
                    {
                        _selectedPlacementId = string.Empty;
                    }
                }
            }
            else
            {
                selectedPlacement = slotSummary.Occupant;
            }

            // Compute live Grid Cursor Footprint & Validation (green / red!)
            HubVec3 cursorFootprint = HubVec3.One;
            PlacementValidationResult cursorValidation = PlacementValidationResult.Valid;
            if (_targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null && !readOnly)
            {
                EvaluateGridCursorValidation(activeZoneDesc, doc, roomLayout, selectedPlacement, out cursorFootprint, out cursorValidation);
            }

            // Build item candidate views & smart-filtered categories
            var allCandidates = new List<HubEditorCatalogItemView>();
            var activeCategories = new List<string> { _allCategoryLabel };
            var activeCategorySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _allCategoryLabel };

            var specs = _catalog.Definitions;
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (spec == null) continue;

                DecorationStockInfo stock = _ownership.GetStock(spec.DecorationId);
                int usedGlobal = doc.CountGlobalPlacements(spec.DecorationId);
                int remaining = stock.IsInfinite ? int.MaxValue : Math.Max(0, stock.OwnedCount - usedGlobal);

                bool tagCompatible;
                if (_targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null)
                {
                    tagCompatible = (spec.PlacementMask & HubPlacementMask.Zone) != 0 &&
                                    HubDescriptorHelpers.AnyTagMatches(activeZoneDesc.AllowedTags, spec.Tags);
                }
                else
                {
                    tagCompatible = activeSlotDesc == null || HubDescriptorHelpers.AnyTagMatches(activeSlotDesc.AllowedTags, spec.Tags);
                }

                if (_filterIncompatibleItems && ((_targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null) || (_targetKind == HubEditorTargetKind.Slot && activeSlotDesc != null)) && !tagCompatible)
                    continue;

                bool equipped = selectedPlacement != null &&
                                string.Equals(selectedPlacement.DecorationId, spec.DecorationId, StringComparison.OrdinalIgnoreCase);
                bool hasStockForPlace = stock.IsUnlocked && (stock.IsInfinite || remaining > 0 || equipped);
                bool isSeasonal = string.Equals(spec.Category, "节日限定", StringComparison.OrdinalIgnoreCase) ||
                                  HubDescriptorHelpers.ContainsTag(spec.Tags, "festival") ||
                                  HubDescriptorHelpers.ContainsTag(spec.Tags, "seasonal");

                allCandidates.Add(new HubEditorCatalogItemView(
                    spec.DecorationId,
                    string.IsNullOrEmpty(spec.DisplayName) ? spec.DecorationId : spec.DisplayName,
                    spec.Category,
                    stock.IsUnlocked,
                    stock.IsInfinite,
                    stock.OwnedCount,
                    remaining,
                    tagCompatible,
                    !readOnly && hasStockForPlace && tagCompatible,
                    equipped,
                    spec.ComplexityCost,
                    isSeasonal));

                if (!string.IsNullOrWhiteSpace(spec.Category) && activeCategorySet.Add(spec.Category))
                    activeCategories.Add(spec.Category);
            }

            var orderedCategories = new List<string>(_allCategories.Count);
            for (int i = 0; i < _allCategories.Count; i++)
            {
                string c = _allCategories[i];
                if (!_filterIncompatibleItems || activeCategorySet.Contains(c))
                    orderedCategories.Add(c);
            }
            for (int i = 0; i < activeCategories.Count; i++)
            {
                if (!orderedCategories.Contains(activeCategories[i]))
                    orderedCategories.Add(activeCategories[i]);
            }

            if (_selectedCategoryIndex >= orderedCategories.Count)
                _selectedCategoryIndex = 0;

            bool allCat = _selectedCategoryIndex == 0 || _selectedCategoryIndex >= orderedCategories.Count;
            string activeCat = !allCat ? orderedCategories[_selectedCategoryIndex] : string.Empty;

            var visible = new List<HubEditorCatalogItemView>(allCandidates.Count);
            for (int i = 0; i < allCandidates.Count; i++)
            {
                var item = allCandidates[i];
                if (allCat || string.Equals(item.Category, activeCat, StringComparison.OrdinalIgnoreCase))
                    visible.Add(item);
            }

            var presets = BuildPresetViews(doc);

            bool hasMultipleVariants = selectedPlacement != null &&
                                       _catalog.TryGet(selectedPlacement.DecorationId, out var occSpec) &&
                                       occSpec.SupportedVariants.Count > 1;

            bool allowFlipTarget = _targetKind == HubEditorTargetKind.Zone
                ? (activeZoneDesc != null && activeZoneDesc.AllowFlipX)
                : (activeSlotDesc == null || activeSlotDesc.AllowFlipX);
            bool allowFlipSpec = selectedPlacement == null ||
                                 !_catalog.TryGet(selectedPlacement.DecorationId, out var flipSpec) ||
                                 flipSpec.AllowFlipX;

            HubRotationMode activeRotMode = _targetKind == HubEditorTargetKind.Zone
                ? (activeZoneDesc != null ? activeZoneDesc.RotationMode : HubRotationMode.Locked)
                : (activeSlotDesc != null ? activeSlotDesc.RotationMode : HubRotationMode.Locked);

            bool isZoneActive = _targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null;
            string secNeg = "前 Z-";
            string secPos = "后 Z+";
            string coordReadout = string.Empty;
            if (isZoneActive)
            {
                if (activeZoneDesc.Orientation == HubZoneOrientation.WallXY || activeZoneDesc.Orientation == HubZoneOrientation.WallZY)
                {
                    secNeg = "下 Y-";
                    secPos = "上 Y+";
                }
                coordReadout = FormatCoordinates(activeZoneDesc.Orientation, _gridCursorPosition);
            }

            string hostName = _hostDisplayNameReader != null ? _hostDisplayNameReader() : string.Empty;

            _state = new HubEditorViewState(
                _room.RoomBindingId,
                readOnly,
                placedCount,
                _room.MaxPlacementCount,
                budgetUsed,
                _room.MaxComplexityBudget,
                doc.Revision,
                activeOverlayMode,
                hasSlot,
                slotSummary,
                orderedCategories,
                _selectedCategoryIndex,
                visible,
                _quickActions,
                canFlip: !readOnly && selectedPlacement != null && allowFlipTarget && allowFlipSpec,
                canCycleVariant: !readOnly && hasMultipleVariants,
                canRemove: !readOnly && selectedPlacement != null,
                canUndo: !readOnly && _editSession.CanUndo,
                canRedo: !readOnly && _editSession.CanRedo,
                canChangeFestivalMode: !readOnly,
                canCommit: !readOnly,
                toastMessage: _toastMessage,
                allSlots: allSlots,
                presets: presets,
                hoveredDecorationId: readOnly ? string.Empty : _hoveredDecorationId,
                activeFestivalId: activeFestivalId,
                isOverviewCameraMode: _isOverviewCameraMode,
                filterIncompatibleItems: _filterIncompatibleItems,
                hostDisplayName: hostName,
                canVisitorCopyLayout: readOnly && _onVisitorCopyLayout != null,
                targetKind: _targetKind,
                hasSelectedZone: hasZone,
                selectedZone: zoneSummary,
                allZones: allZones,
                zonePlacements: zonePlacements,
                selectedPlacement: selectedPlacement,
                gridCursorPosition: _gridCursorPosition,
                gridCursorEuler: _gridCursorEuler,
                gridCursorFootprint: cursorFootprint,
                gridCursorValidation: cursorValidation,
                hasMovePreview: !readOnly && _hasMovePreview,
                movePreviewPosition: _movePreviewPosition,
                movePreviewEuler: _movePreviewEuler,
                movePreviewFootprint: _movePreviewFootprint,
                movePreviewValid: _movePreviewValid,
                gridVisible: !readOnly && _gridVisible && hasZone,
                canNudgePrimary: !readOnly && isZoneActive && selectedPlacement != null,
                canNudgeSecondary: !readOnly && isZoneActive && selectedPlacement != null,
                canNudgeVertical: !readOnly && isZoneActive && selectedPlacement != null && activeZoneDesc.Orientation == HubZoneOrientation.Volume3D,
                canRotate: !readOnly && activeRotMode != HubRotationMode.Locked && (selectedPlacement != null || isZoneActive),
                secondaryAxisNegLabel: secNeg,
                secondaryAxisPosLabel: secPos,
                coordinateReadout: coordReadout);

            if (notify)
                OnStateChanged?.Invoke(_state);
        }

        private void EvaluateGridCursorValidation(
            HubZoneDescriptor zone,
            HubLayoutDocument doc,
            HubRoomLayout roomLayout,
            DecorationPlacement selectedPlacement,
            out HubVec3 footprint,
            out PlacementValidationResult validation)
        {
            if (!string.IsNullOrEmpty(_hoveredDecorationId) && _catalog.TryGet(_hoveredDecorationId, out DecorationSpec hovSpec))
            {
                footprint = hovSpec.FootprintSize;
                string ignoreId = selectedPlacement != null &&
                                  string.Equals(selectedPlacement.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase)
                    ? selectedPlacement.PlacementId
                    : null;
                var cand = new DecorationPlacement(
                    "__cursor_preview__",
                    HubPlacementKind.Zone,
                    zone.ZoneId,
                    hovSpec.DecorationId,
                    new HubLocalPose(_gridCursorPosition, _gridCursorEuler, HubVec3.One));
                validation = HubPlacementValidator.ValidatePlacement(_room, doc, _catalog, _ownership, cand, ignorePlacementId: ignoreId);
                return;
            }

            if (selectedPlacement != null && _catalog.TryGet(selectedPlacement.DecorationId, out DecorationSpec selSpec))
            {
                footprint = selSpec.FootprintSize;
                validation = PlacementValidationResult.Valid;
                return;
            }

            float cell = zone.GridCellSize > 0.05f ? zone.GridCellSize : 0.8f;
            footprint = zone.Orientation switch
            {
                HubZoneOrientation.WallXY => new HubVec3(cell, cell, 0.2f),
                HubZoneOrientation.WallZY => new HubVec3(0.2f, cell, cell),
                _ => new HubVec3(cell, cell, cell)
            };

            // Check empty cursor cell against zone bounds and existing placements
            var cursorBox = HubBounds3.ComputeFootprint(new HubLocalPose(_gridCursorPosition, _gridCursorEuler, HubVec3.One), footprint, zone.Orientation, 0f);
            const float eps = 0.01f;
            bool inside = zone.Orientation switch
            {
                HubZoneOrientation.FloorXZ =>
                    cursorBox.Min.X >= zone.Bounds.Min.X - eps && cursorBox.Max.X <= zone.Bounds.Max.X + eps &&
                    cursorBox.Min.Z >= zone.Bounds.Min.Z - eps && cursorBox.Max.Z <= zone.Bounds.Max.Z + eps,
                HubZoneOrientation.WallXY =>
                    cursorBox.Min.X >= zone.Bounds.Min.X - eps && cursorBox.Max.X <= zone.Bounds.Max.X + eps &&
                    cursorBox.Min.Y >= zone.Bounds.Min.Y - eps && cursorBox.Max.Y <= zone.Bounds.Max.Y + eps,
                HubZoneOrientation.WallZY =>
                    cursorBox.Min.Z >= zone.Bounds.Min.Z - eps && cursorBox.Max.Z <= zone.Bounds.Max.Z + eps &&
                    cursorBox.Min.Y >= zone.Bounds.Min.Y - eps && cursorBox.Max.Y <= zone.Bounds.Max.Y + eps,
                _ => zone.Bounds.ContainsBox(cursorBox, eps)
            };

            if (!inside)
            {
                validation = PlacementValidationResult.Fail(PlacementFailureReason.OutOfBounds);
                return;
            }

            if (roomLayout != null)
            {
                for (int i = 0; i < roomLayout.Placements.Count; i++)
                {
                    var p = roomLayout.Placements[i];
                    if (p.Kind != HubPlacementKind.Zone || !string.Equals(p.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    HubVec3 otherSize = _catalog.TryGet(p.DecorationId, out var os) ? os.FootprintSize : HubVec3.One;
                    float otherMargin = os != null ? os.ClearanceMargin : 0f;
                    var otherBox = HubBounds3.ComputeFootprint(p.LocalPose, otherSize, zone.Orientation, otherMargin);
                    if (cursorBox.Intersects(otherBox))
                    {
                        validation = PlacementValidationResult.Fail(PlacementFailureReason.FootprintCollision, conflictingPlacementId: p.PlacementId);
                        return;
                    }
                }
            }

            validation = PlacementValidationResult.Valid;
        }

        private List<HubEditorZonePlacementSummary> BuildZonePlacements(
            HubRoomLayout roomLayout,
            ResolvedHubComposition activeComp,
            bool mirrorRemoteComp,
            Dictionary<string, int> zoneCounts)
        {
            var list = new List<HubEditorZonePlacementSummary>();
            if (mirrorRemoteComp && activeComp != null)
            {
                for (int i = 0; i < activeComp.Entries.Count; i++)
                {
                    var e = activeComp.Entries[i];
                    if (e.Kind != HubPlacementKind.Zone) continue;
                    var orientation = _room.TryGetZone(e.TargetId, out var z) ? z.Orientation : HubZoneOrientation.FloorXZ;
                    HubVec3 fp = _catalog.TryGet(e.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                    string title = spec != null && !string.IsNullOrEmpty(spec.DisplayName) ? spec.DisplayName : e.DecorationId;
                    zoneCounts.TryGetValue(e.TargetId, out int c);
                    zoneCounts[e.TargetId] = c + 1;
                    list.Add(new HubEditorZonePlacementSummary(
                        e.InstanceKey, e.TargetId, e.DecorationId, title, e.VariantId, e.LocalPose, fp, orientation, isSelected: false));
                }
                return list;
            }

            if (roomLayout == null)
                return list;

            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                var p = roomLayout.Placements[i];
                if (p.Kind != HubPlacementKind.Zone) continue;
                var orientation = _room.TryGetZone(p.TargetId, out var z) ? z.Orientation : HubZoneOrientation.FloorXZ;
                HubVec3 fp = _catalog.TryGet(p.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                string title = spec != null && !string.IsNullOrEmpty(spec.DisplayName) ? spec.DisplayName : p.DecorationId;

                bool suspended = false;
                string blockingFest = string.Empty;
                if (activeComp != null && activeComp.IsPersonalPlacementSuspended(p.PlacementId, out var susp))
                {
                    suspended = true;
                    blockingFest = susp.BlockingFestivalId;
                }

                bool isSel = _targetKind == HubEditorTargetKind.Zone &&
                             string.Equals(p.PlacementId, _selectedPlacementId, StringComparison.OrdinalIgnoreCase);

                zoneCounts.TryGetValue(p.TargetId, out int c);
                zoneCounts[p.TargetId] = c + 1;

                list.Add(new HubEditorZonePlacementSummary(
                    p.PlacementId, p.TargetId, p.DecorationId, title, p.VariantId, p.LocalPose, fp, orientation,
                    isSelected: isSel, isSuspendedByFestival: suspended, blockingFestivalId: blockingFest));
            }
            return list;
        }

        private HubEditorSlotSummary BuildSlotSummary(
            int index,
            HubSlotDescriptor slot,
            HubRoomLayout roomLayout,
            ResolvedHubComposition activeComp,
            bool mirrorRemoteComp)
        {
            DecorationPlacement occupant = null;
            string festivalOccupantId = string.Empty;

            if (activeComp != null)
            {
                for (int i = 0; i < activeComp.Entries.Count; i++)
                {
                    var e = activeComp.Entries[i];
                    if (e.Kind != HubPlacementKind.Slot ||
                        !string.Equals(e.TargetId, slot.SlotId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (e.SourceLayer == HubEntrySourceLayer.Festival)
                    {
                        festivalOccupantId = e.DecorationId;
                    }
                    else if (mirrorRemoteComp && occupant == null)
                    {
                        occupant = new DecorationPlacement(e.InstanceKey, e.Kind, e.TargetId, e.DecorationId, e.LocalPose, e.VariantId);
                    }
                }
            }

            if (!mirrorRemoteComp && roomLayout != null)
                occupant = roomLayout.FindInSlot(slot.SlotId);

            bool suspended = false;
            string blockingFestival = string.Empty;
            if (!mirrorRemoteComp && occupant != null && activeComp != null)
            {
                if (activeComp.IsPersonalPlacementSuspended(occupant.PlacementId, out SuspendedPersonalEntry susp))
                {
                    suspended = true;
                    blockingFestival = susp.BlockingFestivalId;
                }
            }

            return new HubEditorSlotSummary(
                index,
                _room.Slots.Count,
                slot.SlotId,
                slot.DisplayName,
                slot.FestivalPolicy,
                occupant,
                suspended,
                blockingFestival,
                slot.AnchorLocalPosition,
                IsDedicatedFestivalSlotDescriptor(slot),
                festivalOccupantId);
        }

        private List<HubEditorPresetView> BuildPresetViews(HubLayoutDocument doc)
        {
            var list = new List<HubEditorPresetView>();
            if (_presetSlots.Count > 0)
            {
                for (int i = 0; i < _presetSlots.Count; i++)
                {
                    var p = _presetSlots[i];
                    bool isActive = string.Equals(doc.ActivePresetId, p.PresetId, StringComparison.OrdinalIgnoreCase);
                    bool hasSaved = doc.Presets.ContainsKey(p.PresetId) || p.CustomApply != null;
                    list.Add(new HubEditorPresetView(p.PresetId, p.DisplayName, isActive, hasSaved));
                }
                return list;
            }

            foreach (var kv in doc.Presets)
            {
                bool isActive = string.Equals(doc.ActivePresetId, kv.Key, StringComparison.OrdinalIgnoreCase);
                list.Add(new HubEditorPresetView(kv.Key, kv.Value.DisplayName, isActive, true));
            }
            return list;
        }

        private int ComputeBudgetUsed(ResolvedHubComposition comp)
        {
            if (comp == null || comp.Entries == null) return 0;
            int sum = 0;
            for (int i = 0; i < comp.Entries.Count; i++)
            {
                var e = comp.Entries[i];
                if (e.AssetRefKind == HubAssetRefKind.Catalog && _catalog.TryGet(e.DecorationId, out var spec))
                    sum += spec.ComplexityCost;
                else
                    sum += 1;
            }
            return sum;
        }

        private int ComputeBudgetUsed(HubRoomLayout roomLayout)
        {
            if (roomLayout == null) return 0;
            int sum = 0;
            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                sum += _catalog.TryGet(roomLayout.Placements[i].DecorationId, out var spec)
                    ? spec.ComplexityCost
                    : 1;
            }
            return sum;
        }

        public static string FormatCoordinates(HubZoneOrientation orientation, HubVec3 pos) => orientation switch
        {
            HubZoneOrientation.FloorXZ => $"X {pos.X:0.0} · Z {pos.Z:+0.0;-0.0;0.0}",
            HubZoneOrientation.WallXY => $"X {pos.X:0.0} · Y {pos.Y:0.0}",
            HubZoneOrientation.WallZY => $"Z {pos.Z:+0.0;-0.0;0.0} · Y {pos.Y:0.0}",
            _ => $"X {pos.X:0.0} · Y {pos.Y:0.0} · Z {pos.Z:+0.0;-0.0;0.0}"
        };

        public static string TranslateVariantLabel(string variantId) => (variantId ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "warm" => "暖金",
            "frost" => "霜蓝",
            "crimson" => "绯红",
            "gold" => "鎏金",
            "emerald" => "翠霓",
            _ => variantId ?? string.Empty
        };

        public static string TranslateFestivalLabel(string festivalId) => (festivalId ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "christmas" => "圣诞节",
            "new_year" => "元旦",
            "spring_festival" => "春节",
            "mid_autumn" => "中秋",
            "" => string.Empty,
            _ => festivalId
        };

        public static string TranslateFailure(PlacementFailureReason reason) => reason switch
        {
            PlacementFailureReason.ReadOnlyAuthority => "参观模式下无法修改",
            PlacementFailureReason.InsufficientStock => "库存不足或尚未解锁",
            PlacementFailureReason.TagMismatch => "此区域无法摆放该类装饰",
            PlacementFailureReason.PlacementKindNotAllowed => "该装饰不支持网格自由摆放",
            PlacementFailureReason.FootprintCollision => "与已有装饰重叠",
            PlacementFailureReason.OutOfBounds => "超出可摆放网格边界",
            PlacementFailureReason.RotationNotAllowed => "此区域不支持旋转",
            PlacementFailureReason.FlipNotAllowed => "此区域不支持翻转",
            PlacementFailureReason.ComplexityBudgetExceeded => "超出房间负荷上限",
            PlacementFailureReason.MaxRoomPlacementsExceeded => "超出房间数量上限",
            PlacementFailureReason.VariantNotSupported => "暂无其他配色",
            _ => reason.ToString()
        };
    }
}
