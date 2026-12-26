using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
    public enum HubEditorTargetKind : byte
    {
        Slot = 0,
        Zone = 1,
        Track = 2,
        AttachedSurface = 3
    }

    public enum HubEditorToastSeverity : byte
    {
        Info = 0,
        Success = 1,
        Warning = 2,
        Error = 3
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
        public Func<HubEditSession, PlacementValidationResult> CustomApplyValidated { get; }

        public HubEditorPresetSlot(string presetId, string displayName, Action<HubEditSession> customApply = null)
        {
            PresetId = string.IsNullOrWhiteSpace(presetId) ? "preset_1" : presetId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? PresetId : displayName.Trim();
            CustomApply = customApply;
        }

        public HubEditorPresetSlot(string presetId, string displayName, Func<HubEditSession, PlacementValidationResult> customApplyValidated)
        {
            PresetId = string.IsNullOrWhiteSpace(presetId) ? "preset_1" : presetId.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? PresetId : displayName.Trim();
            CustomApplyValidated = customApplyValidated;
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

    public readonly struct HubEditorTrackSummary
    {
        public int Index { get; }
        public int TotalCount { get; }
        public string TrackId { get; }
        public string DisplayName { get; }
        public float Length { get; }
        public float SnapStep { get; }
        public HubRotationMode RotationMode { get; }
        public bool AllowFlipX { get; }
        public int PlacementCount { get; }

        public HubEditorTrackSummary(
            int index,
            int totalCount,
            string trackId,
            string displayName,
            float length,
            float snapStep,
            HubRotationMode rotationMode,
            bool allowFlipX,
            int placementCount)
        {
            Index = index;
            TotalCount = totalCount;
            TrackId = trackId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            Length = length;
            SnapStep = snapStep;
            RotationMode = rotationMode;
            AllowFlipX = allowFlipX;
            PlacementCount = placementCount;
        }
    }

    public readonly struct HubEditorSurfaceParentSummary
    {
        public string ParentPlacementId { get; }
        public string DecorationId { get; }
        public string DisplayName { get; }
        public string ProvidedSurfaceTag { get; }
        public HubVec3 SurfaceBoundsSize { get; }
        public int ChildCount { get; }

        public HubEditorSurfaceParentSummary(
            string parentPlacementId,
            string decorationId,
            string displayName,
            string providedSurfaceTag,
            HubVec3 surfaceBoundsSize,
            int childCount)
        {
            ParentPlacementId = parentPlacementId ?? string.Empty;
            DecorationId = decorationId ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            ProvidedSurfaceTag = providedSurfaceTag ?? string.Empty;
            SurfaceBoundsSize = surfaceBoundsSize;
            ChildCount = childCount;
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
        public bool HasSelectedTrack { get; }
        public HubEditorTrackSummary SelectedTrack { get; }
        public IReadOnlyList<HubEditorTrackSummary> AllTracks { get; }
        public float TrackCursorDistance { get; }
        public bool HasSelectedSurfaceParent { get; }
        public HubEditorSurfaceParentSummary SelectedSurfaceParent { get; }
        public IReadOnlyList<HubEditorSurfaceParentSummary> AvailableSurfaceParents { get; }
        public bool CanStackOnSelectedPlacement { get; }
        public bool HasEditablePersonalSlots { get; }
        public IReadOnlyList<HubEditorZonePlacementSummary> ZonePlacements { get; }
        public IReadOnlyList<HubEditorZonePlacementSummary> TrackPlacements { get; }
        public IReadOnlyList<HubEditorZonePlacementSummary> SurfacePlacements { get; }
        public DecorationPlacement SelectedPlacement { get; }
        public HubVec3 GridCursorPosition { get; }
        public HubVec3 GridCursorEuler { get; }
        public HubVec3 GridCursorFootprint { get; }
        public bool HoverPreviewFlipX { get; }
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
        public bool CanCycleRotationAxis { get; }
        public int SelectedFree3DAxis { get; }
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
        public HubEditorToastSeverity ToastSeverity { get; }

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
            string coordinateReadout = "",
            bool hasSelectedTrack = false,
            HubEditorTrackSummary selectedTrack = default,
            IReadOnlyList<HubEditorTrackSummary> allTracks = null,
            float trackCursorDistance = 0f,
            bool hasSelectedSurfaceParent = false,
            HubEditorSurfaceParentSummary selectedSurfaceParent = default,
            IReadOnlyList<HubEditorSurfaceParentSummary> availableSurfaceParents = null,
            bool canStackOnSelectedPlacement = false,
            bool hasEditablePersonalSlots = false,
            IReadOnlyList<HubEditorZonePlacementSummary> trackPlacements = null,
            IReadOnlyList<HubEditorZonePlacementSummary> surfacePlacements = null,
            bool hoverPreviewFlipX = false,
            bool canCycleRotationAxis = false,
            int selectedFree3DAxis = 0,
            HubEditorToastSeverity toastSeverity = HubEditorToastSeverity.Info)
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
            HasSelectedTrack = hasSelectedTrack;
            SelectedTrack = selectedTrack;
            AllTracks = allTracks ?? Array.Empty<HubEditorTrackSummary>();
            TrackCursorDistance = trackCursorDistance;
            HasSelectedSurfaceParent = hasSelectedSurfaceParent;
            SelectedSurfaceParent = selectedSurfaceParent;
            AvailableSurfaceParents = availableSurfaceParents ?? Array.Empty<HubEditorSurfaceParentSummary>();
            CanStackOnSelectedPlacement = canStackOnSelectedPlacement;
            HasEditablePersonalSlots = hasEditablePersonalSlots;
            ZonePlacements = zonePlacements ?? Array.Empty<HubEditorZonePlacementSummary>();
            TrackPlacements = trackPlacements ?? Array.Empty<HubEditorZonePlacementSummary>();
            SurfacePlacements = surfacePlacements ?? Array.Empty<HubEditorZonePlacementSummary>();
            SelectedPlacement = selectedPlacement;
            GridCursorPosition = gridCursorPosition;
            GridCursorEuler = gridCursorEuler;
            GridCursorFootprint = gridCursorFootprint;
            HoverPreviewFlipX = hoverPreviewFlipX;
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
            CanCycleRotationAxis = canCycleRotationAxis;
            SelectedFree3DAxis = selectedFree3DAxis;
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
            ToastSeverity = toastSeverity;
        }
    }

    /// <summary>
    /// Headless, pure-C# ViewModel driving all hub decoration editing interactions across 2D, 2.5D, and 3D games.
    /// Supports named Slots, planar/volumetric Grid Zones (FloorXZ / WallXY / WallZY / Volume3D),
    /// live collision validation, directional &amp; depth nudging, rotation, presets, Undo/Redo, and fail-closed
    /// <see cref="HubAuthorityMode.RemoteReadOnly"/> enforcement at the command layer.
    /// </summary>
    public sealed class HubDecorationEditorViewModel : IDisposable
    {
        private readonly struct EditorSelectionSnapshot
        {
            public readonly HubEditorTargetKind TargetKind;
            public readonly int SlotIndex;
            public readonly int ZoneIndex;
            public readonly int TrackIndex;
            public readonly string PlacementId;
            public readonly string SurfaceParentId;
            public readonly HubVec3 GridCursorPos;
            public readonly HubVec3 GridCursorEuler;
            public readonly float TrackCursorDist;

            public EditorSelectionSnapshot(
                HubEditorTargetKind kind, int slotIdx, int zoneIdx, int trackIdx,
                string placementId, string surfaceParentId, HubVec3 cursorPos, HubVec3 cursorEuler, float trackDist)
            {
                TargetKind = kind;
                SlotIndex = slotIdx;
                ZoneIndex = zoneIdx;
                TrackIndex = trackIdx;
                PlacementId = placementId ?? string.Empty;
                SurfaceParentId = surfaceParentId ?? string.Empty;
                GridCursorPos = cursorPos;
                GridCursorEuler = cursorEuler;
                TrackCursorDist = trackDist;
            }
        }

        private readonly HubRoomDescriptor _room;
        private readonly HubEditSession _editSession;
        private readonly HubDecorationCatalog _catalog;
        private readonly IDecorationOwnershipProvider _ownership;
        private readonly Func<ResolvedHubComposition> _compositionReader;
        private readonly Action<HubEditSession> _onCommit;
        private readonly Func<HubEditSession, PlacementValidationResult> _onCommitWithResult;
        private readonly Action<bool> _onRequestClose;
        private readonly Func<string> _hostDisplayNameReader;
        private readonly Action _onVisitorCopyLayout;
        private readonly Func<string, string> _labelLocalizer;
        private readonly List<string> _allCategories = new List<string>();
        private readonly List<HubEditorQuickAction> _quickActions = new List<HubEditorQuickAction>();
        private readonly List<HubEditorPresetSlot> _presetSlots = new List<HubEditorPresetSlot>();
        private readonly List<EditorSelectionSnapshot> _selectionUndoStack = new List<EditorSelectionSnapshot>();
        private readonly List<EditorSelectionSnapshot> _selectionRedoStack = new List<EditorSelectionSnapshot>();
        private readonly string _allCategoryLabel;

        private HubEditorTargetKind _targetKind = HubEditorTargetKind.Slot;
        private int _selectedSlotIndex;
        private int _selectedZoneIndex;
        private int _selectedTrackIndex;
        private string _selectedPlacementId = string.Empty;
        private string _selectedSurfaceParentId = string.Empty;
        private float _trackCursorDistance;
        private HubVec3 _gridCursorPosition;
        private HubVec3 _gridCursorEuler;
        private bool _hasMovePreview;
        private string _movePreviewZoneId = string.Empty;
        private HubVec3 _movePreviewPosition;
        private HubVec3 _movePreviewEuler;
        private HubVec3 _movePreviewFootprint;
        private bool _movePreviewValid = true;
        private PlacementValidationResult _movePreviewValidation = PlacementValidationResult.Valid;
        private bool _gridVisible;
        private int _selectedCategoryIndex;
        private string _hoveredDecorationId = string.Empty;
        private bool _isOverviewCameraMode;
        private bool _filterIncompatibleItems;
        private int _selectedFree3DAxis;
        private bool _insideViewModelMutation;
        private long _lastObservedHistoryVersion;
        private bool _disposed;
        private string _toastMessage = string.Empty;
        private HubEditorToastSeverity _toastSeverity = HubEditorToastSeverity.Info;
        private HubEditorViewState _state;

        // Cached catalog eligibility list so transient Hover / MovePreview / Camera / Category toggles
        // never re-run O(specs * placements) validation (F6).
        private string _cachedCatalogKey = string.Empty;
        private List<HubEditorCatalogItemView> _cachedAllCandidates;
        private List<string> _cachedOrderedCategories;

        public HubEditorViewState State => _state;
        public HubRoomDescriptor Room => _room;
        public HubEditSession EditSession => _editSession;
        public HubDecorationCatalog Catalog => _catalog;
        public HubEditorTargetKind TargetKind => _targetKind;
        public int SelectedCategoryIndex => _selectedCategoryIndex;
        public int SelectedFree3DAxis => _selectedFree3DAxis;
        public int SelectedSlotIndex => _selectedSlotIndex;
        public int SelectedZoneIndex => _selectedZoneIndex;
        public int SelectedTrackIndex => _selectedTrackIndex;
        public string SelectedSlotId => _room != null && _selectedSlotIndex >= 0 && _selectedSlotIndex < _room.Slots.Count
            ? _room.Slots[_selectedSlotIndex].SlotId
            : string.Empty;
        public string SelectedZoneId => _room != null && _selectedZoneIndex >= 0 && _selectedZoneIndex < _room.Zones.Count
            ? _room.Zones[_selectedZoneIndex].ZoneId
            : string.Empty;
        public string SelectedTrackId => _room != null && _selectedTrackIndex >= 0 && _selectedTrackIndex < _room.Tracks.Count
            ? _room.Tracks[_selectedTrackIndex].TrackId
            : string.Empty;
        public string SelectedSurfaceParentId => _selectedSurfaceParentId;
        public string SelectedPlacementId => _selectedPlacementId;

        public event Action<HubEditorViewState> OnStateChanged;
        public event Action<string, PlacementValidationResult> OnPlacementActionRejected;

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
            Action onVisitorCopyLayout = null,
            Func<HubEditSession, PlacementValidationResult> onCommitWithResult = null,
            Func<string, string> labelLocalizer = null)
        {
            _room = room ?? throw new ArgumentNullException(nameof(room));
            _editSession = editSession ?? throw new ArgumentNullException(nameof(editSession));
            _catalog = catalog ?? new HubDecorationCatalog(Array.Empty<DecorationSpec>());
            _ownership = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            _compositionReader = compositionReader;
            _onCommit = onCommit;
            _onCommitWithResult = onCommitWithResult;
            _onRequestClose = onRequestClose;
            _hostDisplayNameReader = hostDisplayNameReader;
            _onVisitorCopyLayout = onVisitorCopyLayout;
            _labelLocalizer = labelLocalizer;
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
            _lastObservedHistoryVersion = _editSession.HistoryVersion;
            _editSession.OnWorkingDocumentChanged += HandleExternalSessionDocumentChanged;
            RebuildState(notify: false);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _editSession.OnWorkingDocumentChanged -= HandleExternalSessionDocumentChanged;
            OnStateChanged = null;
        }

        private void HandleExternalSessionDocumentChanged(HubLayoutDocument _)
        {
            if (_disposed || _insideViewModelMutation)
                return;

            long curVersion = _editSession.HistoryVersion;
            if (curVersion != _lastObservedHistoryVersion)
            {
                int maxDepth = Math.Max(4, _editSession.MaxUndoDepth);
                switch (_editSession.LastHistoryChange)
                {
                    case HubEditHistoryChangeKind.Edit:
                        _selectionUndoStack.Add(CaptureSelectionSnapshot());
                        while (_selectionUndoStack.Count > maxDepth)
                            _selectionUndoStack.RemoveAt(0);
                        _selectionRedoStack.Clear();
                        break;

                    case HubEditHistoryChangeKind.Undo:
                        if (_selectionUndoStack.Count > 0)
                        {
                            _selectionRedoStack.Add(CaptureSelectionSnapshot());
                            RestoreSelectionSnapshot(_selectionUndoStack[_selectionUndoStack.Count - 1]);
                            _selectionUndoStack.RemoveAt(_selectionUndoStack.Count - 1);
                        }
                        break;

                    case HubEditHistoryChangeKind.Redo:
                        if (_selectionRedoStack.Count > 0)
                        {
                            _selectionUndoStack.Add(CaptureSelectionSnapshot());
                            while (_selectionUndoStack.Count > maxDepth)
                                _selectionUndoStack.RemoveAt(0);
                            RestoreSelectionSnapshot(_selectionRedoStack[_selectionRedoStack.Count - 1]);
                            _selectionRedoStack.RemoveAt(_selectionRedoStack.Count - 1);
                        }
                        break;

                    case HubEditHistoryChangeKind.Commit:
                    case HubEditHistoryChangeKind.Revert:
                        _selectionUndoStack.Clear();
                        _selectionRedoStack.Clear();
                        break;
                }
                _lastObservedHistoryVersion = curVersion;
            }

            ReconcileSelectionWithWorkingDocument();
            RebuildState(notify: true);
        }

        public void CycleFree3DRotationAxis()
        {
            _selectedFree3DAxis = (_selectedFree3DAxis + 1) % 3;
            string axisLabel = _selectedFree3DAxis == 0 ? "Y 水平" : (_selectedFree3DAxis == 1 ? "X 俯仰" : "Z 侧翻");
            Refresh(LocalizeOrFallback($"rotate_axis_{_selectedFree3DAxis}", $"旋转轴：{axisLabel}"));
        }

        /// <summary>
        /// Clears the currently selected placement while staying on the active Track, AttachedSurface, or Zone
        /// so the player can freely add additional items onto the same Track or Tabletop without replacing existing ones.
        /// </summary>
        public void StartPlaceNewOnActiveTarget()
        {
            _selectedPlacementId = string.Empty;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _gridCursorEuler = HubVec3.Zero;

            if (_targetKind == HubEditorTargetKind.Track && TryGetActiveTrack(out var track))
            {
                _trackCursorDistance = FindOpenTrackCursorDistance(track);
                _gridCursorPosition = track.EvaluatePosition(_trackCursorDistance);
            }
            else if (_targetKind == HubEditorTargetKind.AttachedSurface)
            {
                _gridCursorPosition = FindOpenSurfaceCursorPosition(_selectedSurfaceParentId);
            }
            else if (_targetKind == HubEditorTargetKind.Zone && TryGetActiveZone(out var zone))
            {
                _gridCursorPosition = ComputeDefaultCursorForZone(zone);
            }

            RebuildState(notify: true);
        }

        private void InitializeDefaultTargetFromLayout()
        {
            bool hasAnyPersonalSlot = HasAnyPersonalSlotDescriptor();
            if (_room.Zones.Count == 0)
            {
                if (!hasAnyPersonalSlot && _room.Tracks.Count > 0)
                {
                    _targetKind = HubEditorTargetKind.Track;
                    _selectedTrackIndex = 0;
                    _trackCursorDistance = _room.Tracks[0].Length * 0.5f;
                    _gridCursorPosition = _room.Tracks[0].EvaluatePosition(_trackCursorDistance);
                    return;
                }
                _targetKind = HubEditorTargetKind.Slot;
                return;
            }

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

        public void Refresh(string toastOverride = null) => RefreshWithSeverity(toastOverride, null, reuseCatalogCache: false);

        private void RefreshWithSeverity(string toastOverride, HubEditorToastSeverity? severity, bool reuseCatalogCache)
        {
            if (toastOverride != null)
            {
                _toastMessage = toastOverride;
                _toastSeverity = severity ?? HubEditorToastSeverity.Info;
            }
            else if (severity.HasValue)
            {
                _toastSeverity = severity.Value;
            }
            RebuildState(notify: true, reuseCatalogCache: reuseCatalogCache);
        }

        private void ClearTransientFeedbackOnTargetSwitch()
        {
            _toastMessage = string.Empty;
            _toastSeverity = HubEditorToastSeverity.Info;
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
            ClearTransientFeedbackOnTargetSwitch();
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
            ClearTransientFeedbackOnTargetSwitch();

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

        public void SelectTrackByIndex(int index, float? initialDistance = null)
        {
            if (_room.Tracks.Count == 0)
                return;
            int count = _room.Tracks.Count;
            int nextIndex = ((index % count) + count) % count;
            bool wasSameTrack = _targetKind == HubEditorTargetKind.Track && _selectedTrackIndex == nextIndex;
            _selectedTrackIndex = nextIndex;
            var track = _room.Tracks[_selectedTrackIndex];

            _targetKind = HubEditorTargetKind.Track;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _isOverviewCameraMode = false;
            _selectedCategoryIndex = 0;
            ClearTransientFeedbackOnTargetSwitch();

            if (initialDistance.HasValue)
            {
                _selectedPlacementId = string.Empty;
                _trackCursorDistance = HubVec3.ClampFloat(initialDistance.Value, 0f, track.Length);
                _gridCursorPosition = track.EvaluatePosition(_trackCursorDistance);
                _gridCursorEuler = HubVec3.Zero;
            }
            else if (wasSameTrack && !string.IsNullOrEmpty(_selectedPlacementId))
            {
                // Clicking an already-active Track pill switches to new-item placement cursor so adding a 2nd/3rd item takes 1 click.
                _selectedPlacementId = string.Empty;
                _trackCursorDistance = FindOpenTrackCursorDistance(track);
                _gridCursorPosition = track.EvaluatePosition(_trackCursorDistance);
                _gridCursorEuler = HubVec3.Zero;
            }
            else
            {
                DecorationPlacement first = FindFirstPlacementOnTrack(track.TrackId);
                if (first != null)
                {
                    _selectedPlacementId = first.PlacementId;
                    _trackCursorDistance = track.ProjectDistance(first.LocalPose.Position, out _);
                    _gridCursorPosition = first.LocalPose.Position;
                    _gridCursorEuler = first.LocalPose.EulerAngles;
                }
                else
                {
                    _selectedPlacementId = string.Empty;
                    _trackCursorDistance = track.Length * 0.5f;
                    _gridCursorPosition = track.EvaluatePosition(_trackCursorDistance);
                    _gridCursorEuler = HubVec3.Zero;
                }
            }

            RebuildState(notify: true);
        }

        public bool SelectTrackById(string trackId, float? initialDistance = null)
        {
            if (!TryFindTrackIndex(trackId, out int idx))
                return false;
            SelectTrackByIndex(idx, initialDistance);
            return true;
        }

        public bool SelectSurfaceParentById(string parentPlacementId, HubVec3? localSurfacePos = null)
        {
            if (string.IsNullOrWhiteSpace(parentPlacementId))
                return false;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return false;
            var parent = roomLayout.FindByPlacementId(parentPlacementId);
            if (parent == null || !_catalog.TryGet(parent.DecorationId, out var parentSpec) || !parentSpec.ProvidesSurface)
                return false;
            if (parent.Kind == HubPlacementKind.Zone && _room.TryGetZone(parent.TargetId, out var z) && !z.AllowStacking)
                return false;

            bool wasSameParent = _targetKind == HubEditorTargetKind.AttachedSurface &&
                                 string.Equals(_selectedSurfaceParentId, parent.PlacementId, StringComparison.OrdinalIgnoreCase);

            _targetKind = HubEditorTargetKind.AttachedSurface;
            _selectedSurfaceParentId = parent.PlacementId;
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _isOverviewCameraMode = false;
            _selectedCategoryIndex = 0;
            ClearTransientFeedbackOnTargetSwitch();

            if (localSurfacePos.HasValue)
            {
                _selectedPlacementId = string.Empty;
                _gridCursorPosition = new HubVec3(localSurfacePos.Value.X, 0f, localSurfacePos.Value.Z);
                _gridCursorEuler = HubVec3.Zero;
            }
            else if (wasSameParent && !string.IsNullOrEmpty(_selectedPlacementId))
            {
                _selectedPlacementId = string.Empty;
                _gridCursorPosition = FindOpenSurfaceCursorPosition(parent.PlacementId);
                _gridCursorEuler = HubVec3.Zero;
            }
            else
            {
                DecorationPlacement firstChild = FindFirstChildOnSurface(parent.PlacementId);
                if (firstChild != null)
                {
                    _selectedPlacementId = firstChild.PlacementId;
                    _gridCursorPosition = firstChild.LocalPose.Position;
                    _gridCursorEuler = firstChild.LocalPose.EulerAngles;
                }
                else
                {
                    _selectedPlacementId = string.Empty;
                    _gridCursorPosition = HubVec3.Zero;
                    _gridCursorEuler = HubVec3.Zero;
                }
            }

            RebuildState(notify: true);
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
                ClearTransientFeedbackOnTargetSwitch();
                RebuildState(notify: true);
                return true;
            }

            if (p.Kind == HubPlacementKind.Track && TryFindTrackIndex(p.TargetId, out int tIdx))
            {
                _targetKind = HubEditorTargetKind.Track;
                _selectedTrackIndex = tIdx;
                _selectedPlacementId = p.PlacementId;
                _trackCursorDistance = _room.Tracks[tIdx].ProjectDistance(p.LocalPose.Position, out _);
                _gridCursorPosition = p.LocalPose.Position;
                _gridCursorEuler = p.LocalPose.EulerAngles;
                _hoveredDecorationId = string.Empty;
                _hasMovePreview = false;
                _isOverviewCameraMode = false;
                ClearTransientFeedbackOnTargetSwitch();
                RebuildState(notify: true);
                return true;
            }

            if (p.Kind == HubPlacementKind.AttachedSurface && !string.IsNullOrEmpty(p.ParentPlacementId))
            {
                _targetKind = HubEditorTargetKind.AttachedSurface;
                _selectedSurfaceParentId = p.ParentPlacementId;
                _selectedPlacementId = p.PlacementId;
                _gridCursorPosition = p.LocalPose.Position;
                _gridCursorEuler = p.LocalPose.EulerAngles;
                _hoveredDecorationId = string.Empty;
                _hasMovePreview = false;
                _isOverviewCameraMode = false;
                ClearTransientFeedbackOnTargetSwitch();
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
            ClearTransientFeedbackOnTargetSwitch();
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
            if (_targetKind == HubEditorTargetKind.Track && _room.Tracks.Count > 0)
            {
                var trackItems = CollectPlacementsOnTrack(SelectedTrackId);
                if (trackItems.Count > 0)
                {
                    int curIdx = FindPlacementIndexInList(trackItems, _selectedPlacementId);
                    int nextIdx = curIdx < 0
                        ? (direction >= 0 ? 0 : trackItems.Count - 1)
                        : (((curIdx + direction) % trackItems.Count) + trackItems.Count) % trackItems.Count;
                    SelectPlacementById(trackItems[nextIdx].PlacementId);
                    return;
                }
                SelectTrackByIndex(_selectedTrackIndex + direction);
                return;
            }

            if (_targetKind == HubEditorTargetKind.AttachedSurface && !string.IsNullOrEmpty(_selectedSurfaceParentId))
            {
                var surfItems = CollectChildrenOnSurface(_selectedSurfaceParentId);
                if (surfItems.Count > 0)
                {
                    int curIdx = FindPlacementIndexInList(surfItems, _selectedPlacementId);
                    int nextIdx = curIdx < 0
                        ? (direction >= 0 ? 0 : surfItems.Count - 1)
                        : (((curIdx + direction) % surfItems.Count) + surfItems.Count) % surfItems.Count;
                    SelectPlacementById(surfItems[nextIdx].PlacementId);
                    return;
                }
                return;
            }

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
            RebuildState(notify: true, reuseCatalogCache: true);
        }

        public void HoverDecoration(string decorationId)
        {
            string normalized = (decorationId ?? string.Empty).Trim();
            if (string.Equals(_hoveredDecorationId, normalized, StringComparison.OrdinalIgnoreCase))
                return;
            _hoveredDecorationId = normalized;
            _hasMovePreview = false;
            RebuildState(notify: true, reuseCatalogCache: true);
        }

        public void ClearHoverDecoration()
        {
            if (string.IsNullOrEmpty(_hoveredDecorationId))
                return;
            _hoveredDecorationId = string.Empty;
            RebuildState(notify: true, reuseCatalogCache: true);
        }

        public void SetOverviewCameraMode(bool overview)
        {
            if (_isOverviewCameraMode == overview)
                return;
            _isOverviewCameraMode = overview;
            RebuildState(notify: true, reuseCatalogCache: true);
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
            string normalizedId = (decorationId ?? string.Empty).Trim();
            return _targetKind switch
            {
                HubEditorTargetKind.Zone => PlaceInActiveZone(normalizedId),
                HubEditorTargetKind.Track => PlaceInActiveTrack(normalizedId),
                HubEditorTargetKind.AttachedSurface => PlaceInActiveSurface(normalizedId),
                _ => PlaceInSelectedSlot(normalizedId)
            };
        }

        public PlacementValidationResult PlaceInSelectedSlot(string decorationId)
        {
            decorationId = (decorationId ?? string.Empty).Trim();
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "RemoteReadOnly");
                RefreshWithSeverity(TranslateFailure(ro.Reason), HubEditorToastSeverity.Error, reuseCatalogCache: true);
                return ro;
            }

            if (string.IsNullOrEmpty(SelectedSlotId))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            // Same-item protection matching Track/Zone/AttachedSurface: never cascade-delete stacked children on duplicate click!
            if (_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var curRoomLayout))
            {
                var curOcc = curRoomLayout.FindInSlot(SelectedSlotId);
                if (curOcc != null && string.Equals(curOcc.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                {
                    _hoveredDecorationId = string.Empty;
                    _hasMovePreview = false;
                    Refresh(LocalizeOrFallback("slot_already_equipped", $"当前展位已摆放：{ResolveSpecTitle(decorationId)}"));
                    return PlacementValidationResult.Valid;
                }
            }

            var result = ExecuteTrackedSessionMutation(() => _editSession.TryPlace(
                _room.RoomBindingId,
                HubPlacementKind.Slot,
                SelectedSlotId,
                decorationId,
                HubLocalPose.Identity,
                out _,
                replaceOccupiedSlot: true));

            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            string title = ResolveSpecTitle(decorationId);
            RefreshWithSeverity(
                result.IsValid ? $"已摆放：{title}" : $"无法摆放：{TranslateFailure(result.Reason)}",
                result.IsValid ? HubEditorToastSeverity.Success : HubEditorToastSeverity.Error,
                reuseCatalogCache: false);
            return result;
        }

        public PlacementValidationResult PlaceInActiveTrack(string decorationId)
        {
            decorationId = (decorationId ?? string.Empty).Trim();
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }
            if (!TryGetActiveTrack(out HubTrackDescriptor track))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement selected = GetSelectedTrackPlacement();
            string title = ResolveSpecTitle(decorationId);
            HubVec3 pos = track.EvaluatePosition(_trackCursorDistance);
            var pose = new HubLocalPose(pos, _gridCursorEuler, HubVec3.One);

            DecorationPlacement placed = null;
            PlacementValidationResult result;
            if (selected != null && string.Equals(selected.TargetId, track.TrackId, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(selected.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                {
                    _hoveredDecorationId = string.Empty;
                    Refresh($"轨道已摆放：{title}");
                    return PlacementValidationResult.Valid;
                }
                bool keepFlip = selected.LocalPose.FlipX && _catalog.TryGet(decorationId, out var ns) && ns.AllowFlipX;
                result = ExecuteTrackedSessionMutation(() => _editSession.TryReplacePlacement(
                    _room.RoomBindingId, selected.PlacementId, decorationId,
                    new HubLocalPose(selected.LocalPose.Position, selected.LocalPose.EulerAngles, HubVec3.One, keepFlip),
                    out placed));
            }
            else
            {
                result = ExecuteTrackedSessionMutation(() =>
                    _editSession.TryPlace(_room.RoomBindingId, HubPlacementKind.Track, track.TrackId, decorationId, pose, out placed));
            }

            _hoveredDecorationId = string.Empty;
            if (result.IsValid && placed != null)
            {
                _selectedPlacementId = placed.PlacementId;
                _trackCursorDistance = track.ProjectDistance(placed.LocalPose.Position, out _);
                _gridCursorPosition = placed.LocalPose.Position;
                _gridCursorEuler = placed.LocalPose.EulerAngles;
                _hasMovePreview = false;
                RefreshWithSeverity($"已摆放至轨道：{title}", HubEditorToastSeverity.Success, reuseCatalogCache: false);
            }
            else
            {
                RefreshWithSeverity($"无法摆放：{TranslateFailure(result.Reason)}", HubEditorToastSeverity.Error, reuseCatalogCache: true);
            }
            return result;
        }

        public PlacementValidationResult PlaceInActiveSurface(string decorationId)
        {
            decorationId = (decorationId ?? string.Empty).Trim();
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }
            if (string.IsNullOrEmpty(_selectedSurfaceParentId))
                return PlacementValidationResult.Fail(PlacementFailureReason.ParentNotFound);

            DecorationPlacement selected = GetSelectedSurfaceChildPlacement();
            string title = ResolveSpecTitle(decorationId);
            var pose = new HubLocalPose(new HubVec3(_gridCursorPosition.X, 0f, _gridCursorPosition.Z), _gridCursorEuler, HubVec3.One);

            DecorationPlacement placed = null;
            PlacementValidationResult result;
            if (selected != null && string.Equals(selected.ParentPlacementId, _selectedSurfaceParentId, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(selected.DecorationId, decorationId, StringComparison.OrdinalIgnoreCase))
                {
                    _hoveredDecorationId = string.Empty;
                    Refresh($"台面已摆放：{title}");
                    return PlacementValidationResult.Valid;
                }
                bool keepFlip = selected.LocalPose.FlipX && _catalog.TryGet(decorationId, out var ns) && ns.AllowFlipX;
                result = ExecuteTrackedSessionMutation(() => _editSession.TryReplacePlacement(
                    _room.RoomBindingId, selected.PlacementId, decorationId,
                    new HubLocalPose(selected.LocalPose.Position, selected.LocalPose.EulerAngles, HubVec3.One, keepFlip),
                    out placed));
            }
            else
            {
                result = ExecuteTrackedSessionMutation(() => _editSession.TryPlace(
                    _room.RoomBindingId, HubPlacementKind.AttachedSurface, string.Empty, decorationId, pose, out placed,
                    parentPlacementId: _selectedSurfaceParentId));
            }

            _hoveredDecorationId = string.Empty;
            if (result.IsValid && placed != null)
            {
                _selectedPlacementId = placed.PlacementId;
                _gridCursorPosition = placed.LocalPose.Position;
                _gridCursorEuler = placed.LocalPose.EulerAngles;
                _hasMovePreview = false;
                RefreshWithSeverity($"已叠放至台面：{title}", HubEditorToastSeverity.Success, reuseCatalogCache: false);
            }
            else
            {
                RefreshWithSeverity($"无法叠放：{TranslateFailure(result.Reason)}", HubEditorToastSeverity.Error, reuseCatalogCache: true);
            }
            return result;
        }

        public PlacementValidationResult PlaceInActiveZone(string decorationId)
        {
            decorationId = (decorationId ?? string.Empty).Trim();
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority, "RemoteReadOnly");
                RefreshWithSeverity(TranslateFailure(ro.Reason), HubEditorToastSeverity.Error, reuseCatalogCache: true);
                return ro;
            }

            if (!TryGetActiveZone(out HubZoneDescriptor zone))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            DecorationPlacement selectedZonePlacement = GetSelectedZonePlacement();
            string title = ResolveSpecTitle(decorationId);
            HubLocalPose candidatePose = BuildZoneCandidatePose(zone, decorationId, selectedZonePlacement);

            DecorationPlacement placed = null;
            PlacementValidationResult result;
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

                result = ExecuteTrackedSessionMutation(() => _editSession.TryReplacePlacement(
                    _room.RoomBindingId,
                    selectedZonePlacement.PlacementId,
                    decorationId,
                    candidatePose,
                    out placed));
            }
            else
            {
                result = ExecuteTrackedSessionMutation(() => _editSession.TryPlace(
                    _room.RoomBindingId,
                    HubPlacementKind.Zone,
                    zone.ZoneId,
                    decorationId,
                    candidatePose,
                    out placed));
            }

            _hoveredDecorationId = string.Empty;
            if (result.IsValid && placed != null)
            {
                _selectedPlacementId = placed.PlacementId;
                _gridCursorPosition = placed.LocalPose.Position;
                _gridCursorEuler = placed.LocalPose.EulerAngles;
                _hasMovePreview = false;
                RefreshWithSeverity($"已摆放：{title} · {FormatCoordinates(zone.Orientation, placed.LocalPose.Position)}", HubEditorToastSeverity.Success, reuseCatalogCache: false);
            }
            else
            {
                _hasMovePreview = true;
                _movePreviewZoneId = zone.ZoneId;
                _movePreviewPosition = zone.SnapPosition(candidatePose.Position);
                _movePreviewEuler = candidatePose.EulerAngles;
                _movePreviewFootprint = _catalog.TryGet(decorationId, out var failSpec) ? failSpec.FootprintSize : HubVec3.One;
                _movePreviewValid = false;
                RefreshWithSeverity($"无法摆放：{TranslateFailure(result.Reason)}", HubEditorToastSeverity.Error, reuseCatalogCache: true);
            }
            return result;
        }

        private HubLocalPose BuildZoneCandidatePose(HubZoneDescriptor zone, string decorationId, DecorationPlacement selectedZonePlacement)
        {
            if (selectedZonePlacement != null &&
                string.Equals(selectedZonePlacement.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
            {
                // Keep exact FlipX inheritance rule shared between Hover preview and actual Commit!
                bool keepFlip = selectedZonePlacement.LocalPose.FlipX &&
                                zone.AllowFlipX &&
                                (!_catalog.TryGet(decorationId, out var spec) || spec.AllowFlipX);
                return new HubLocalPose(selectedZonePlacement.LocalPose.Position, selectedZonePlacement.LocalPose.EulerAngles, HubVec3.One, keepFlip);
            }

            return new HubLocalPose(zone.SnapPosition(_gridCursorPosition), _gridCursorEuler, HubVec3.One, flipX: false);
        }

        public PlacementValidationResult MoveSelectedByGridDelta(int stepPrimary, int stepSecondary, int stepVertical = 0)
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            if (_targetKind == HubEditorTargetKind.Track && TryGetActiveTrack(out HubTrackDescriptor track))
            {
                float stepT = track.SnapStep > 0.01f ? track.SnapStep : 0.5f;
                DecorationPlacement selTrack = GetSelectedTrackPlacement();
                if (selTrack == null)
                {
                    _trackCursorDistance = HubVec3.ClampFloat(_trackCursorDistance + stepPrimary * stepT, 0f, track.Length);
                    _gridCursorPosition = track.EvaluatePosition(_trackCursorDistance);
                    _hasMovePreview = false;
                    Refresh($"轨道光标 · D {_trackCursorDistance:0.0}m");
                    return PlacementValidationResult.Valid;
                }

                float nextDist = HubVec3.ClampFloat(track.ProjectDistance(selTrack.LocalPose.Position, out _) + stepPrimary * stepT, 0f, track.Length);
                HubVec3 nextPos = track.EvaluatePosition(nextDist);
                var resT = ExecuteTrackedSessionMutation(() => _editSession.TryMoveOrRetarget(_room.RoomBindingId, selTrack.PlacementId, HubPlacementKind.Track, track.TrackId, selTrack.LocalPose.WithPosition(nextPos)));
                if (resT.IsValid)
                {
                    _trackCursorDistance = nextDist;
                    _gridCursorPosition = nextPos;
                    _hasMovePreview = false;
                    RefreshWithSeverity($"已沿轨道移动 · D {nextDist:0.0}m", HubEditorToastSeverity.Success, reuseCatalogCache: false);
                }
                else
                {
                    OnPlacementActionRejected?.Invoke(selTrack.PlacementId, resT);
                    RefreshWithSeverity($"无法移动：{TranslateFailure(resT.Reason)}", HubEditorToastSeverity.Error, reuseCatalogCache: true);
                }
                return resT;
            }

            if (_targetKind == HubEditorTargetKind.AttachedSurface && !string.IsNullOrEmpty(_selectedSurfaceParentId))
            {
                const float surfStep = 0.25f;
                HubVec3 deltaS = new HubVec3(stepPrimary * surfStep, 0f, stepSecondary * surfStep);
                DecorationPlacement selChild = GetSelectedSurfaceChildPlacement();
                if (selChild == null)
                {
                    _gridCursorPosition = new HubVec3(_gridCursorPosition.X + deltaS.X, 0f, _gridCursorPosition.Z + deltaS.Z);
                    Refresh($"台面光标 · X {_gridCursorPosition.X:0.00} · Z {_gridCursorPosition.Z:0.00}");
                    return PlacementValidationResult.Valid;
                }

                HubVec3 nextSurfPos = new HubVec3(selChild.LocalPose.Position.X + deltaS.X, 0f, selChild.LocalPose.Position.Z + deltaS.Z);
                var resS = ExecuteTrackedSessionMutation(() => _editSession.TryMoveOrRetarget(_room.RoomBindingId, selChild.PlacementId, HubPlacementKind.AttachedSurface, string.Empty, selChild.LocalPose.WithPosition(nextSurfPos), _selectedSurfaceParentId));
                if (resS.IsValid)
                {
                    _gridCursorPosition = nextSurfPos;
                    RefreshWithSeverity($"已调整台面位置 · X {nextSurfPos.X:0.00} · Z {nextSurfPos.Z:0.00}", HubEditorToastSeverity.Success, reuseCatalogCache: false);
                }
                else
                {
                    OnPlacementActionRejected?.Invoke(selChild.PlacementId, resS);
                    RefreshWithSeverity($"无法移动：{TranslateFailure(resS.Reason)}", HubEditorToastSeverity.Error, reuseCatalogCache: true);
                }
                return resS;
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
                // Move empty placement cursor across the grid (including Volume3D vertical elevation!)
                _gridCursorPosition = ClampAndSnapToZone(zone, _gridCursorPosition + delta);
                _hasMovePreview = false;
                Refresh($"网格光标 · {FormatCoordinates(zone.Orientation, _gridCursorPosition)}");
                return PlacementValidationResult.Valid;
            }

            HubVec3 desired = selected.LocalPose.Position + delta;
            return MoveSelectedToZonePosition(zone.ZoneId, desired);
        }

        /// <summary>
        /// Validates and previews a pointer-drag destination without mutating working state or pushing Undo entries.
        /// Call <see cref="CommitMovePreview"/> on pointer release for a single atomic Undo transaction.
        /// </summary>
        public PlacementValidationResult PreviewMoveSelectedToZonePosition(string zoneId, HubVec3 localPosition)
        {
            if (_editSession.IsReadOnly)
                return PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
            if (!TryFindZoneIndex(zoneId, out int zIdx))
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var zone = _room.Zones[zIdx];
            DecorationPlacement selected = GetSelectedZonePlacement();
            if (selected == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            HubVec3 snapped = zone.SnapPosition(localPosition);
            HubLocalPose targetPose = selected.LocalPose.WithPosition(snapped);
            // Run the EXACT same full subtree simulation as Commit (including stacked child re-validation on AllowStacking=false zones!).
            var check = _editSession.SimulateMoveOrRetarget(
                _room.RoomBindingId,
                selected.PlacementId,
                HubPlacementKind.Zone,
                zone.ZoneId,
                targetPose);

            _hasMovePreview = true;
            _movePreviewZoneId = zone.ZoneId;
            _movePreviewPosition = snapped;
            _movePreviewEuler = selected.LocalPose.EulerAngles;
            _movePreviewFootprint = _catalog.TryGet(selected.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
            _movePreviewValid = check.IsValid;
            _movePreviewValidation = check;
            RefreshWithSeverity(
                check.IsValid
                    ? LocalizeOrFallback("drag_release_valid", $"松手放置 · {FormatCoordinates(zone.Orientation, snapped)}")
                    : LocalizeOrFallback("drag_release_invalid", $"无法移动：{TranslateFailure(check.Reason)}"),
                check.IsValid ? HubEditorToastSeverity.Info : HubEditorToastSeverity.Error,
                reuseCatalogCache: true);
            return check;
        }

        public PlacementValidationResult CommitMovePreview()
        {
            if (!_hasMovePreview)
                return PlacementValidationResult.Valid;

            string targetZoneId = string.IsNullOrEmpty(_movePreviewZoneId) ? SelectedZoneId : _movePreviewZoneId;
            HubVec3 targetPos = _movePreviewPosition;
            bool wasValid = _movePreviewValid;
            PlacementValidationResult previewResult = _movePreviewValidation;

            if (!wasValid)
            {
                _hasMovePreview = false;
                _movePreviewZoneId = string.Empty;
                var rejected = !previewResult.IsValid
                    ? previewResult
                    : PlacementValidationResult.Fail(PlacementFailureReason.FootprintCollision);
                if (!string.IsNullOrEmpty(_selectedPlacementId))
                    OnPlacementActionRejected?.Invoke(_selectedPlacementId, rejected);
                RefreshWithSeverity(
                    LocalizeOrFallback("move_conflict_reverted", $"无法移动：{TranslateFailure(rejected.Reason)}，已还原原位"),
                    HubEditorToastSeverity.Error,
                    reuseCatalogCache: true);
                return rejected;
            }

            return MoveSelectedToZonePosition(targetZoneId, targetPos);
        }

        public void CancelMovePreview()
        {
            if (!_hasMovePreview)
                return;
            _hasMovePreview = false;
            _movePreviewZoneId = string.Empty;
            RebuildState(notify: true, reuseCatalogCache: true);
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
                _movePreviewZoneId = string.Empty;
                RebuildState(notify: true);
                return PlacementValidationResult.Valid;
            }

            HubLocalPose targetPose = selected.LocalPose.WithPosition(snapped);
            var result = ExecuteTrackedSessionMutation(() => _editSession.TryMoveOrRetarget(
                _room.RoomBindingId,
                selected.PlacementId,
                HubPlacementKind.Zone,
                zone.ZoneId,
                targetPose));

            if (result.IsValid)
            {
                _selectedZoneIndex = zIdx;
                _gridCursorPosition = snapped;
                _hasMovePreview = false;
                _movePreviewZoneId = string.Empty;
                RefreshWithSeverity(LocalizeOrFallback("move_ok", $"已移动 · {FormatCoordinates(zone.Orientation, snapped)}"), HubEditorToastSeverity.Success, reuseCatalogCache: false);
            }
            else
            {
                _hasMovePreview = true;
                _movePreviewZoneId = zone.ZoneId;
                _movePreviewPosition = snapped;
                _movePreviewEuler = selected.LocalPose.EulerAngles;
                _movePreviewFootprint = _catalog.TryGet(selected.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                _movePreviewValid = false;
                OnPlacementActionRejected?.Invoke(selected.PlacementId, result);
                RefreshWithSeverity(LocalizeOrFallback("move_fail", $"无法移动：{TranslateFailure(result.Reason)}"), HubEditorToastSeverity.Error, reuseCatalogCache: true);
            }
            return result;
        }

        /// <summary>
        /// Source-compatible zero-parameter overload preserving <c>Func&lt;PlacementValidationResult&gt;</c> method-group binding.
        /// Uses <see cref="SelectedFree3DAxis"/> when the active target uses <see cref="HubRotationMode.Free3D"/>.
        /// </summary>
        public PlacementValidationResult RotateSelectedStep() => RotateSelectedStep(_selectedFree3DAxis);

        public PlacementValidationResult RotateSelectedStep(int free3DAxis)
        {
            if (_editSession.IsReadOnly)
            {
                var ro = PlacementValidationResult.Fail(PlacementFailureReason.ReadOnlyAuthority);
                Refresh(TranslateFailure(ro.Reason));
                return ro;
            }

            HubRotationMode rotMode = ResolveActiveRotationMode();
            if (rotMode == HubRotationMode.Locked)
            {
                var locked = PlacementValidationResult.Fail(PlacementFailureReason.RotationNotAllowed);
                RefreshWithSeverity(TranslateFailure(locked.Reason), HubEditorToastSeverity.Error, reuseCatalogCache: true);
                return locked;
            }

            DecorationPlacement selected = GetActiveSelectedPlacement();
            if (selected == null)
            {
                _gridCursorEuler = StepEuler(rotMode, _gridCursorEuler, free3DAxis);
                _hasMovePreview = false;
                Refresh($"预设旋转：{(int)Math.Round(ExtractPrimaryAngle(rotMode, _gridCursorEuler, free3DAxis))}°");
                return PlacementValidationResult.Valid;
            }

            HubVec3 nextEuler = StepEuler(rotMode, selected.LocalPose.EulerAngles, free3DAxis);
            HubLocalPose nextPose = selected.LocalPose.WithEulerAngles(nextEuler);
            var result = ExecuteTrackedSessionMutation(() => _editSession.TryMoveOrRetarget(
                _room.RoomBindingId,
                selected.PlacementId,
                selected.Kind,
                selected.TargetId,
                nextPose,
                selected.ParentPlacementId,
                replaceOccupiedSlot: false));

            if (result.IsValid)
            {
                _gridCursorEuler = nextEuler;
                _hasMovePreview = false;
                RefreshWithSeverity(LocalizeOrFallback("rotate_ok", $"已旋转至 {(int)Math.Round(ExtractPrimaryAngle(rotMode, nextEuler, free3DAxis))}°"), HubEditorToastSeverity.Success, reuseCatalogCache: false);
            }
            else
            {
                _hasMovePreview = true;
                _movePreviewZoneId = selected.TargetId;
                _movePreviewPosition = selected.LocalPose.Position;
                _movePreviewEuler = nextEuler;
                _movePreviewFootprint = _catalog.TryGet(selected.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                _movePreviewValid = false;
                OnPlacementActionRejected?.Invoke(selected.PlacementId, result);
                RefreshWithSeverity(LocalizeOrFallback("rotate_fail", $"无法旋转：{TranslateFailure(result.Reason)}"), HubEditorToastSeverity.Error, reuseCatalogCache: true);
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

            var result = ExecuteTrackedSessionMutation(() => _editSession.TryFlipX(_room.RoomBindingId, occ.PlacementId));
            _hasMovePreview = false;
            if (!result.IsValid)
                OnPlacementActionRejected?.Invoke(occ.PlacementId, result);
            RefreshWithSeverity(result.IsValid ? "已水平翻转" : TranslateFailure(result.Reason), result.IsValid ? HubEditorToastSeverity.Success : HubEditorToastSeverity.Error, reuseCatalogCache: false);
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
            var result = ExecuteTrackedSessionMutation(() => _editSession.TrySetVariant(_room.RoomBindingId, occ.PlacementId, nextVariant));
            _hasMovePreview = false;
            RefreshWithSeverity(result.IsValid ? $"配色已切换：{LocalizeVariantLabel(nextVariant)}" : TranslateFailure(result.Reason), result.IsValid ? HubEditorToastSeverity.Success : HubEditorToastSeverity.Error, reuseCatalogCache: false);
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
            var result = ExecuteTrackedSessionMutation(() => _editSession.TryRemove(_room.RoomBindingId, occ.PlacementId));
            if (result.IsValid && (wasZone || occ.Kind == HubPlacementKind.Track || occ.Kind == HubPlacementKind.AttachedSurface))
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
            if (_editSession.IsReadOnly)
                return false;

            _insideViewModelMutation = true;
            bool undone;
            try
            {
                undone = _editSession.Undo();
                _lastObservedHistoryVersion = _editSession.HistoryVersion;
            }
            finally
            {
                _insideViewModelMutation = false;
            }

            if (!undone)
                return false;

            if (_selectionUndoStack.Count > 0)
            {
                _selectionRedoStack.Add(CaptureSelectionSnapshot());
                RestoreSelectionSnapshot(_selectionUndoStack[_selectionUndoStack.Count - 1]);
                _selectionUndoStack.RemoveAt(_selectionUndoStack.Count - 1);
            }
            ReconcileSelectionWithWorkingDocument();
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _movePreviewZoneId = string.Empty;
            Refresh("已撤销");
            return true;
        }

        public bool Redo()
        {
            if (_editSession.IsReadOnly)
                return false;

            _insideViewModelMutation = true;
            bool redone;
            try
            {
                redone = _editSession.Redo();
                _lastObservedHistoryVersion = _editSession.HistoryVersion;
            }
            finally
            {
                _insideViewModelMutation = false;
            }

            if (!redone)
                return false;

            if (_selectionRedoStack.Count > 0)
            {
                int maxDepth = Math.Max(4, _editSession.MaxUndoDepth);
                _selectionUndoStack.Add(CaptureSelectionSnapshot());
                while (_selectionUndoStack.Count > maxDepth)
                    _selectionUndoStack.RemoveAt(0);
                RestoreSelectionSnapshot(_selectionRedoStack[_selectionRedoStack.Count - 1]);
                _selectionRedoStack.RemoveAt(_selectionRedoStack.Count - 1);
            }
            ReconcileSelectionWithWorkingDocument();
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _movePreviewZoneId = string.Empty;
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

            var result = ExecuteTrackedSessionMutation(() => _editSession.TrySetFestivalOverlayMode(next));
            string label = next switch
            {
                HubFestivalOverlayMode.AtmosphereOnly => LocalizeOrFallback("overlay_atmosphere", "仅保留节日氛围"),
                HubFestivalOverlayMode.Off => LocalizeOrFallback("overlay_off", "已关闭节日装扮"),
                _ => LocalizeOrFallback("overlay_blend", "已开启节日装扮")
            };
            Refresh(result.IsValid ? label : TranslateFailure(result.Reason));
            return result;
        }

        /// <summary>
        /// Source-compatible one-parameter overload preserving <c>Func&lt;string, bool&gt;</c> method-group binding.
        /// </summary>
        public bool SelectPreset(string presetId) => SelectPreset(presetId, forceResetIfActive: false);

        public bool SelectPreset(string presetId, bool forceResetIfActive)
        {
            if (_editSession.IsReadOnly)
            {
                Refresh("参观模式下无法修改布局");
                return false;
            }

            if (string.IsNullOrWhiteSpace(presetId))
                return false;

            string trimmed = presetId.Trim();
            string prevActive = _editSession.WorkingDocument.ActivePresetId;

            // Clicking the currently active preset does NOT discard unsaved edits unless explicitly asked to reset.
            if (!forceResetIfActive &&
                string.Equals(prevActive, trimmed, StringComparison.OrdinalIgnoreCase) &&
                _editSession.WorkingDocument.Presets.ContainsKey(trimmed))
            {
                Refresh($"当前已处于{ResolvePresetDisplayName(trimmed)}");
                return true;
            }

            HubEditorPresetSlot slotDef = null;
            for (int i = 0; i < _presetSlots.Count; i++)
            {
                if (string.Equals(_presetSlots[i].PresetId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    slotDef = _presetSlots[i];
                    break;
                }
            }

            var batchRes = ExecuteTrackedSessionMutation(() => _editSession.TryExecuteBatch(sandbox =>
            {
                if (!string.IsNullOrWhiteSpace(prevActive) && !string.Equals(prevActive, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    var savePrev = sandbox.TrySavePreset(prevActive, ResolvePresetDisplayName(prevActive));
                    if (!savePrev.IsValid) return savePrev;
                }

                if (sandbox.WorkingDocument.Presets.ContainsKey(trimmed) && !forceResetIfActive)
                    return sandbox.TryApplyPreset(trimmed);

                if (slotDef != null && slotDef.CustomApplyValidated != null)
                {
                    var customRes = slotDef.CustomApplyValidated(sandbox);
                    if (!customRes.IsValid) return customRes;
                    return sandbox.TrySavePreset(trimmed, slotDef.DisplayName);
                }

                if (slotDef != null && slotDef.CustomApply != null)
                {
                    var trackedRes = sandbox.TryExecuteTrackedAction(slotDef.CustomApply);
                    if (!trackedRes.IsValid) return trackedRes;
                    return sandbox.TrySavePreset(trimmed, slotDef.DisplayName);
                }

                return sandbox.TrySavePreset(trimmed, ResolvePresetDisplayName(trimmed));
            }));

            if (!batchRes.IsValid)
            {
                Refresh($"无法切换方案：{TranslateFailure(batchRes.Reason)}");
                return false;
            }

            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _movePreviewZoneId = string.Empty;
            RealignSelectionAfterPresetSwitch();
            Refresh($"已切换至{ResolvePresetDisplayName(trimmed)}");
            return true;
        }

        public bool CommitAndClose()
        {
            if (_editSession.IsReadOnly)
            {
                Refresh("参观模式下无法保存");
                return false;
            }

            PlacementValidationResult commitResult;
            _insideViewModelMutation = true;
            try
            {
                if (_onCommitWithResult != null)
                {
                    commitResult = _onCommitWithResult(_editSession);
                }
                else if (_onCommit != null)
                {
                    int attemptsBefore = _editSession.CommitAttemptCount;
                    _onCommit(_editSession);
                    // Require an actual verifiable TryCommit attempt by the legacy callback;
                    // a no-op or Revert()-only callback must NEVER masquerade as a successful save.
                    commitResult = _editSession.CommitAttemptCount > attemptsBefore
                        ? _editSession.LastCommitResult
                        : PlacementValidationResult.Fail(PlacementFailureReason.StoreWriteRejected, "Legacy commit callback did not perform a commit attempt.");
                }
                else
                {
                    commitResult = _editSession.TryCommit(out _);
                }
                _lastObservedHistoryVersion = _editSession.HistoryVersion;
            }
            finally
            {
                _insideViewModelMutation = false;
            }

            if (!commitResult.IsValid)
            {
                Refresh($"无法保存：{TranslateFailure(commitResult.Reason)}");
                return false;
            }

            _selectionUndoStack.Clear();
            _selectionRedoStack.Clear();
            _onRequestClose?.Invoke(false);
            return true;
        }

        public void CancelAndClose()
        {
            _insideViewModelMutation = true;
            try
            {
                if (!_editSession.IsReadOnly)
                    _editSession.Revert();
                _lastObservedHistoryVersion = _editSession.HistoryVersion;
            }
            finally
            {
                _insideViewModelMutation = false;
            }
            _selectionUndoStack.Clear();
            _selectionRedoStack.Clear();
            _hoveredDecorationId = string.Empty;
            _hasMovePreview = false;
            _movePreviewZoneId = string.Empty;
            RebuildState(notify: true);
            _onRequestClose?.Invoke(true);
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

        private EditorSelectionSnapshot CaptureSelectionSnapshot() =>
            new EditorSelectionSnapshot(
                _targetKind, _selectedSlotIndex, _selectedZoneIndex, _selectedTrackIndex,
                _selectedPlacementId, _selectedSurfaceParentId, _gridCursorPosition, _gridCursorEuler, _trackCursorDistance);

        private void RestoreSelectionSnapshot(EditorSelectionSnapshot snap)
        {
            _targetKind = snap.TargetKind;
            _selectedSlotIndex = snap.SlotIndex;
            _selectedZoneIndex = snap.ZoneIndex;
            _selectedTrackIndex = snap.TrackIndex;
            _selectedPlacementId = snap.PlacementId;
            _selectedSurfaceParentId = snap.SurfaceParentId;
            _gridCursorPosition = snap.GridCursorPos;
            _gridCursorEuler = snap.GridCursorEuler;
            _trackCursorDistance = snap.TrackCursorDist;
        }

        private PlacementValidationResult ExecuteTrackedSessionMutation(Func<PlacementValidationResult> mutation)
        {
            EditorSelectionSnapshot before = CaptureSelectionSnapshot();
            long historyBefore = _editSession.HistoryVersion;
            _insideViewModelMutation = true;
            PlacementValidationResult result;
            try
            {
                result = mutation();
                _lastObservedHistoryVersion = _editSession.HistoryVersion;
            }
            finally
            {
                _insideViewModelMutation = false;
            }

            // Commit selection snapshot and clear selection Redo whenever a new document edit history entry was recorded,
            // including when the Undo stack is already at MaxUndoDepth and evicts its oldest item.
            if (_editSession.HistoryVersion != historyBefore && _editSession.LastHistoryChange == HubEditHistoryChangeKind.Edit)
            {
                int maxDepth = Math.Max(4, _editSession.MaxUndoDepth);
                _selectionUndoStack.Add(before);
                while (_selectionUndoStack.Count > maxDepth)
                    _selectionUndoStack.RemoveAt(0);
                _selectionRedoStack.Clear();
            }

            return result;
        }

        private List<DecorationPlacement> CollectPlacementsOnTrack(string trackId)
        {
            var list = new List<DecorationPlacement>();
            if (string.IsNullOrEmpty(trackId) || !_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var rl))
                return list;
            for (int i = 0; i < rl.Placements.Count; i++)
            {
                var p = rl.Placements[i];
                if (p.Kind == HubPlacementKind.Track && string.Equals(p.TargetId, trackId, StringComparison.OrdinalIgnoreCase))
                    list.Add(p);
            }
            return list;
        }

        private List<DecorationPlacement> CollectChildrenOnSurface(string parentId)
        {
            var list = new List<DecorationPlacement>();
            if (string.IsNullOrEmpty(parentId) || !_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var rl))
                return list;
            for (int i = 0; i < rl.Placements.Count; i++)
            {
                var p = rl.Placements[i];
                if (p.Kind == HubPlacementKind.AttachedSurface && string.Equals(p.ParentPlacementId, parentId, StringComparison.OrdinalIgnoreCase))
                    list.Add(p);
            }
            return list;
        }

        private static int FindPlacementIndexInList(List<DecorationPlacement> items, string placementId)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].PlacementId, placementId, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private float FindOpenTrackCursorDistance(HubTrackDescriptor track)
        {
            if (track == null || track.Length <= 0.001f || !float.IsFinite(track.Length))
                return 0f;
            var existing = CollectPlacementsOnTrack(track.TrackId);
            if (existing.Count == 0)
                return track.Length * 0.5f;

            double step = track.SnapStep > 0.05f ? track.SnapStep : Math.Max(0.5, track.Length / 8.0);
            double edgeMargin = Math.Min(track.Length * 0.25, Math.Max(0.5, step));
            double startD = track.SnapStep > 0.05f ? Math.Ceiling(edgeMargin / step) * step : edgeMargin;
            double endD = track.Length - startD;
            if (startD > endD)
            {
                startD = track.Length * 0.5;
                endD = startD;
            }

            // Strictly bounded integer index scan (<= 256 samples) so arbitrarily huge track lengths
            // (e.g. 20,000,000 with SnapStep=1) never stall at float ULP precision or block the main thread.
            const int maxSamples = 256;
            double span = Math.Max(0.0, endD - startD);
            long rawSteps = step > 1e-6 ? (long)Math.Floor(span / step) : 0L;
            int sampleCount = rawSteps <= 0L ? 0 : (int)Math.Min(maxSamples, rawSteps);
            double sampleStride = sampleCount > 0 ? Math.Max(step, Math.Ceiling((double)rawSteps / sampleCount) * step) : 0.0;

            float bestDist = (float)(track.Length * 0.5);
            float bestClearance = -1f;
            for (int idx = 0; idx <= sampleCount; idx++)
            {
                double rawD = idx == sampleCount ? endD : Math.Min(endD, startD + idx * sampleStride);
                if (track.SnapStep > 0.05f)
                    rawD = Math.Round(rawD / step) * step;
                float clamped = (float)Math.Max(startD, Math.Min(endD, rawD));
                float minGap = float.MaxValue;
                for (int i = 0; i < existing.Count; i++)
                {
                    float ed = track.ProjectDistance(existing[i].LocalPose.Position, out _);
                    float gap = Math.Abs(clamped - ed);
                    if (gap < minGap) minGap = gap;
                }
                if (minGap > bestClearance)
                {
                    bestClearance = minGap;
                    bestDist = clamped;
                }
            }
            return bestDist;
        }

        private HubVec3 FindOpenSurfaceCursorPosition(string parentId)
        {
            var existing = CollectChildrenOnSurface(parentId);
            if (existing.Count == 0)
                return HubVec3.Zero;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var rl))
                return HubVec3.Zero;
            var parent = rl.FindByPlacementId(parentId);
            if (parent == null || !_catalog.TryGet(parent.DecorationId, out var pSpec))
                return HubVec3.Zero;

            // Find a representative surface-compatible catalog item (if any) to validate candidate open spots
            // against true footprint bounds & sibling collisions.
            DecorationSpec probeSpec = null;
            var defs = _catalog.Definitions;
            for (int i = 0; i < defs.Count; i++)
            {
                var d = defs[i];
                if (d == null || (d.PlacementMask & HubPlacementMask.AttachedSurface) == 0)
                    continue;
                if (d.RequiredSurfaceTags.Count > 0 && !HubDescriptorHelpers.ContainsTag(d.RequiredSurfaceTags, pSpec.ProvidedSurfaceTag))
                    continue;
                probeSpec = d;
                break;
            }

            float halfX = Math.Max(0.1f, pSpec.SurfaceBoundsSize.X * 0.5f);
            float halfZ = Math.Max(0.1f, pSpec.SurfaceBoundsSize.Z * 0.5f);
            float marginX = probeSpec != null ? Math.Min(halfX * 0.9f, Math.Max(0.05f, probeSpec.FootprintSize.X * 0.5f + probeSpec.ClearanceMargin)) : halfX * 0.25f;
            float marginZ = probeSpec != null ? Math.Min(halfZ * 0.9f, Math.Max(0.05f, probeSpec.FootprintSize.Z * 0.5f + probeSpec.ClearanceMargin)) : halfZ * 0.25f;
            float usableX = Math.Max(0f, halfX - marginX);
            float usableZ = Math.Max(0f, halfZ - marginZ);

            // Sample bounded 5x5 interior grid strictly within usable half-extents (e.g. X=0.5, Z=0 on 2x2 table).
            const int gridN = 5;
            string previewId = _editSession.PreviewNextPlacementId(_room.RoomBindingId);
            HubVec3 bestValid = HubVec3.Zero;
            float bestValidGap = -1f;
            bool foundValid = false;
            HubVec3 bestFallback = HubVec3.Zero;
            float bestFallbackGap = -1f;

            for (int ix = 0; ix < gridN; ix++)
            {
                float tx = gridN > 1 ? (ix / (float)(gridN - 1)) * 2f - 1f : 0f;
                float cx = tx * usableX;
                for (int iz = 0; iz < gridN; iz++)
                {
                    float tz = gridN > 1 ? (iz / (float)(gridN - 1)) * 2f - 1f : 0f;
                    float cz = tz * usableZ;
                    var candPos = new HubVec3(cx, 0f, cz);

                    float minSq = float.MaxValue;
                    for (int i = 0; i < existing.Count; i++)
                    {
                        float sq = (candPos - existing[i].LocalPose.Position).SqrMagnitude;
                        if (sq < minSq) minSq = sq;
                    }

                    if (minSq > bestFallbackGap)
                    {
                        bestFallbackGap = minSq;
                        bestFallback = candPos;
                    }

                    if (probeSpec != null)
                    {
                        var candPlacement = new DecorationPlacement(
                            previewId,
                            HubPlacementKind.AttachedSurface,
                            string.Empty,
                            probeSpec.DecorationId,
                            new HubLocalPose(candPos, _gridCursorEuler, HubVec3.One),
                            probeSpec.DefaultVariantId,
                            parentId);
                        var val = HubPlacementValidator.ValidatePlacement(
                            _room, _editSession.WorkingDocument, _catalog, _ownership, candPlacement,
                            ignorePlacementId: null, allowReplaceOccupiedSlot: false);
                        if (val.IsValid && minSq > bestValidGap)
                        {
                            bestValidGap = minSq;
                            bestValid = candPos;
                            foundValid = true;
                        }
                    }
                }
            }

            return foundValid ? bestValid : bestFallback;
        }

        private List<HubEditorZonePlacementSummary> BuildTrackOrSurfacePlacements(
            HubRoomLayout roomLayout,
            ResolvedHubComposition activeComp,
            bool mirrorRemoteComp,
            HubPlacementKind kind,
            string targetOrParentId)
        {
            var list = new List<HubEditorZonePlacementSummary>();
            if (string.IsNullOrEmpty(targetOrParentId))
                return list;

            if (mirrorRemoteComp)
            {
                if (activeComp == null)
                    return list;
                for (int i = 0; i < activeComp.Entries.Count; i++)
                {
                    var e = activeComp.Entries[i];
                    if (e.Kind != kind) continue;
                    string matchKey = kind == HubPlacementKind.AttachedSurface ? e.ParentInstanceKey : e.TargetId;
                    if (!string.Equals(matchKey, targetOrParentId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    HubVec3 fp = _catalog.TryGet(e.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                    string title = ResolveSpecTitle(e.DecorationId);
                    list.Add(new HubEditorZonePlacementSummary(
                        e.InstanceKey, matchKey, e.DecorationId, title, e.VariantId, e.LocalPose, fp, HubZoneOrientation.FloorXZ, isSelected: false));
                }
                return list;
            }

            if (roomLayout == null)
                return list;
            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                var p = roomLayout.Placements[i];
                if (p.Kind != kind) continue;
                string matchKey = kind == HubPlacementKind.AttachedSurface ? p.ParentPlacementId : p.TargetId;
                if (!string.Equals(matchKey, targetOrParentId, StringComparison.OrdinalIgnoreCase))
                    continue;
                HubVec3 fp = _catalog.TryGet(p.DecorationId, out var spec) ? spec.FootprintSize : HubVec3.One;
                string title = ResolveSpecTitle(p.DecorationId);
                bool isSel = string.Equals(p.PlacementId, _selectedPlacementId, StringComparison.OrdinalIgnoreCase);
                list.Add(new HubEditorZonePlacementSummary(
                    p.PlacementId, matchKey, p.DecorationId, title, p.VariantId, p.LocalPose, fp, HubZoneOrientation.FloorXZ, isSelected: isSel));
            }
            return list;
        }

        private void ReconcileSelectionWithWorkingDocument()
        {
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return;

            if (!string.IsNullOrEmpty(_selectedPlacementId))
            {
                var actual = roomLayout.FindByPlacementId(_selectedPlacementId);
                if (actual != null)
                {
                    if (actual.Kind == HubPlacementKind.Zone && TryFindZoneIndex(actual.TargetId, out int zIdx))
                    {
                        _targetKind = HubEditorTargetKind.Zone;
                        _selectedZoneIndex = zIdx;
                        _gridCursorPosition = actual.LocalPose.Position;
                        _gridCursorEuler = actual.LocalPose.EulerAngles;
                    }
                    else if (actual.Kind == HubPlacementKind.Track && TryFindTrackIndex(actual.TargetId, out int tIdx))
                    {
                        _targetKind = HubEditorTargetKind.Track;
                        _selectedTrackIndex = tIdx;
                        _trackCursorDistance = _room.Tracks[tIdx].ProjectDistance(actual.LocalPose.Position, out _);
                        _gridCursorPosition = actual.LocalPose.Position;
                        _gridCursorEuler = actual.LocalPose.EulerAngles;
                    }
                    else if (actual.Kind == HubPlacementKind.AttachedSurface && !string.IsNullOrEmpty(actual.ParentPlacementId))
                    {
                        _targetKind = HubEditorTargetKind.AttachedSurface;
                        _selectedSurfaceParentId = actual.ParentPlacementId;
                        _gridCursorPosition = actual.LocalPose.Position;
                        _gridCursorEuler = actual.LocalPose.EulerAngles;
                    }
                    else if (actual.Kind == HubPlacementKind.Slot)
                    {
                        for (int i = 0; i < _room.Slots.Count; i++)
                        {
                            if (string.Equals(_room.Slots[i].SlotId, actual.TargetId, StringComparison.OrdinalIgnoreCase))
                            {
                                _targetKind = HubEditorTargetKind.Slot;
                                _selectedSlotIndex = i;
                                break;
                            }
                        }
                    }
                }
                else
                {
                    _selectedPlacementId = string.Empty;
                }
            }

            if (_targetKind == HubEditorTargetKind.AttachedSurface &&
                (string.IsNullOrEmpty(_selectedSurfaceParentId) || roomLayout.FindByPlacementId(_selectedSurfaceParentId) == null))
            {
                _selectedSurfaceParentId = string.Empty;
                _targetKind = _room.Zones.Count > 0 ? HubEditorTargetKind.Zone : HubEditorTargetKind.Slot;
            }
        }

        private bool TryFindTrackIndex(string trackId, out int index)
        {
            index = -1;
            if (string.IsNullOrWhiteSpace(trackId) || _room.Tracks.Count == 0)
                return false;
            string trimmed = trackId.Trim();
            for (int i = 0; i < _room.Tracks.Count; i++)
            {
                if (string.Equals(_room.Tracks[i].TrackId, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    return true;
                }
            }
            return false;
        }

        private bool TryGetActiveTrack(out HubTrackDescriptor track)
        {
            if (_room.Tracks.Count > 0 && _selectedTrackIndex >= 0 && _selectedTrackIndex < _room.Tracks.Count)
            {
                track = _room.Tracks[_selectedTrackIndex];
                return true;
            }
            track = null;
            return false;
        }

        private DecorationPlacement FindFirstPlacementOnTrack(string trackId)
        {
            if (string.IsNullOrWhiteSpace(trackId)) return null;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return null;
            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                var p = roomLayout.Placements[i];
                if (p.Kind == HubPlacementKind.Track && string.Equals(p.TargetId, trackId, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }

        private DecorationPlacement FindFirstChildOnSurface(string parentPlacementId)
        {
            if (string.IsNullOrWhiteSpace(parentPlacementId)) return null;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout))
                return null;
            for (int i = 0; i < roomLayout.Placements.Count; i++)
            {
                var p = roomLayout.Placements[i];
                if (p.Kind == HubPlacementKind.AttachedSurface && string.Equals(p.ParentPlacementId, parentPlacementId, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }

        private DecorationPlacement GetSelectedTrackPlacement()
        {
            if (string.IsNullOrEmpty(_selectedPlacementId)) return null;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout)) return null;
            var p = roomLayout.FindByPlacementId(_selectedPlacementId);
            return p != null && p.Kind == HubPlacementKind.Track ? p : null;
        }

        private DecorationPlacement GetSelectedSurfaceChildPlacement()
        {
            if (string.IsNullOrEmpty(_selectedPlacementId)) return null;
            if (!_editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout)) return null;
            var p = roomLayout.FindByPlacementId(_selectedPlacementId);
            return p != null && p.Kind == HubPlacementKind.AttachedSurface ? p : null;
        }

        private HubRotationMode ResolveActiveRotationMode()
        {
            if (_targetKind == HubEditorTargetKind.Zone && TryGetActiveZone(out var zone))
                return zone.RotationMode;
            if (_targetKind == HubEditorTargetKind.Track && TryGetActiveTrack(out var track))
                return track.RotationMode;
            if (_targetKind == HubEditorTargetKind.AttachedSurface)
                return HubRotationMode.Step90Yaw;
            if (_targetKind == HubEditorTargetKind.Slot && _room.TryGetSlot(SelectedSlotId, out var slot))
                return slot.RotationMode;
            return HubRotationMode.Locked;
        }

        private string LocalizeOrFallback(string key, string fallback)
        {
            if (_labelLocalizer != null)
            {
                string localized = _labelLocalizer(key);
                if (!string.IsNullOrEmpty(localized))
                    return localized;
            }
            return fallback;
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
            return _targetKind switch
            {
                HubEditorTargetKind.Zone => GetSelectedZonePlacement(),
                HubEditorTargetKind.Track => GetSelectedTrackPlacement(),
                HubEditorTargetKind.AttachedSurface => GetSelectedSurfaceChildPlacement(),
                _ => GetCurrentSlotOccupant()
            };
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

        private static HubVec3 StepEuler(HubRotationMode mode, HubVec3 current, int free3DAxis = 0)
        {
            return mode switch
            {
                HubRotationMode.Step90Yaw => new HubVec3(0f, Wrap360(current.Y + 90f), 0f),
                HubRotationMode.Step45Yaw => new HubVec3(0f, Wrap360(current.Y + 45f), 0f),
                HubRotationMode.FreeYaw => new HubVec3(0f, Wrap360(current.Y + 90f), 0f),
                HubRotationMode.Step90RollZ => new HubVec3(0f, 0f, Wrap360(current.Z + 90f)),
                HubRotationMode.FreeRollZ => new HubVec3(0f, 0f, Wrap360(current.Z + 90f)),
                HubRotationMode.Step90RollX => new HubVec3(Wrap360(current.X + 90f), 0f, 0f),
                HubRotationMode.FreeRollX => new HubVec3(Wrap360(current.X + 90f), 0f, 0f),
                HubRotationMode.Free3D => free3DAxis switch
                {
                    1 => new HubVec3(Wrap360(current.X + 90f), current.Y, current.Z),
                    2 => new HubVec3(current.X, current.Y, Wrap360(current.Z + 90f)),
                    _ => new HubVec3(current.X, Wrap360(current.Y + 90f), current.Z)
                },
                _ => current
            };
        }

        private static float ExtractPrimaryAngle(HubRotationMode mode, HubVec3 euler, int free3DAxis) => mode switch
        {
            HubRotationMode.Step90RollZ or HubRotationMode.FreeRollZ => euler.Z,
            HubRotationMode.Step90RollX or HubRotationMode.FreeRollX => euler.X,
            HubRotationMode.Free3D => free3DAxis == 1 ? euler.X : (free3DAxis == 2 ? euler.Z : euler.Y),
            _ => euler.Y
        };

        private static float Wrap360(float angle)
        {
            float m = angle % 360f;
            if (m < 0f) m += 360f;
            return Math.Abs(m - 360f) < 0.01f ? 0f : m;
        }

        public string LocalizeVariantLabel(string variantId)
        {
            string trimmed = (variantId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
                return string.Empty;
            if (_labelLocalizer != null)
            {
                string scoped = _labelLocalizer($"variant:{trimmed}");
                if (!string.IsNullOrWhiteSpace(scoped) && !string.Equals(scoped, $"variant:{trimmed}", StringComparison.Ordinal))
                    return scoped;
                string direct = _labelLocalizer(trimmed);
                if (!string.IsNullOrWhiteSpace(direct) && !string.Equals(direct, trimmed, StringComparison.Ordinal))
                    return direct;
            }
            return TranslateVariantLabel(trimmed);
        }

        public string LocalizeFestivalLabel(string festivalId)
        {
            string trimmed = (festivalId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
                return string.Empty;
            if (_labelLocalizer != null)
            {
                string scoped = _labelLocalizer($"festival:{trimmed}");
                if (!string.IsNullOrWhiteSpace(scoped) && !string.Equals(scoped, $"festival:{trimmed}", StringComparison.Ordinal))
                    return scoped;
                string direct = _labelLocalizer(trimmed);
                if (!string.IsNullOrWhiteSpace(direct) && !string.Equals(direct, trimmed, StringComparison.Ordinal))
                    return direct;
            }
            return TranslateFestivalLabel(trimmed);
        }

        public string ResolveSpecTitle(string decorationId)
        {
            string id = (decorationId ?? string.Empty).Trim();
            string fallback = _catalog.TryGet(id, out var spec) && !string.IsNullOrEmpty(spec.DisplayName)
                ? spec.DisplayName
                : id;
            return LocalizeOrFallback($"deco:{id}", fallback);
        }

        private static bool IsDedicatedFestivalSlotDescriptor(HubSlotDescriptor slot) =>
            slot != null && !slot.IsPlayerEditable;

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

        private void RebuildState(bool notify, bool reuseCatalogCache = false)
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

            // Build summaries for ALL tracks & available stackable surface parents
            var allTracks = new List<HubEditorTrackSummary>(_room.Tracks.Count);
            for (int i = 0; i < _room.Tracks.Count; i++)
            {
                var tr = _room.Tracks[i];
                int tCount = 0;
                if (!mirrorRemoteComp && roomLayout != null)
                {
                    for (int pi = 0; pi < roomLayout.Placements.Count; pi++)
                    {
                        if (roomLayout.Placements[pi].Kind == HubPlacementKind.Track &&
                            string.Equals(roomLayout.Placements[pi].TargetId, tr.TrackId, StringComparison.OrdinalIgnoreCase))
                            tCount++;
                    }
                }
                allTracks.Add(new HubEditorTrackSummary(i, _room.Tracks.Count, tr.TrackId, tr.DisplayName, tr.Length, tr.SnapStep, tr.RotationMode, tr.AllowFlipX, tCount));
            }

            bool hasTrack = allTracks.Count > 0;
            int clampedTrackIdx = hasTrack ? Math.Max(0, Math.Min(_selectedTrackIndex, allTracks.Count - 1)) : 0;
            HubTrackDescriptor activeTrackDesc = hasTrack ? _room.Tracks[clampedTrackIdx] : null;
            HubEditorTrackSummary trackSummary = hasTrack ? allTracks[clampedTrackIdx] : default;

            var surfaceParents = new List<HubEditorSurfaceParentSummary>();
            DecorationSpec activeSurfaceParentSpec = null;
            HubEditorSurfaceParentSummary activeSurfaceParentSummary = default;
            bool hasSelectedSurfaceParent = false;
            if (!mirrorRemoteComp && roomLayout != null)
            {
                for (int i = 0; i < roomLayout.Placements.Count; i++)
                {
                    var p = roomLayout.Placements[i];
                    if (!_catalog.TryGet(p.DecorationId, out var pSpec) || !pSpec.ProvidesSurface)
                        continue;
                    if (p.Kind == HubPlacementKind.Zone && _room.TryGetZone(p.TargetId, out var pZone) && !pZone.AllowStacking)
                        continue;
                    int cCount = 0;
                    for (int ci = 0; ci < roomLayout.Placements.Count; ci++)
                    {
                        if (roomLayout.Placements[ci].Kind == HubPlacementKind.AttachedSurface &&
                            string.Equals(roomLayout.Placements[ci].ParentPlacementId, p.PlacementId, StringComparison.OrdinalIgnoreCase))
                            cCount++;
                    }
                    var spSum = new HubEditorSurfaceParentSummary(
                        p.PlacementId, p.DecorationId, ResolveSpecTitle(p.DecorationId),
                        pSpec.ProvidedSurfaceTag, pSpec.SurfaceBoundsSize, cCount);
                    surfaceParents.Add(spSum);
                    if (string.Equals(p.PlacementId, _selectedSurfaceParentId, StringComparison.OrdinalIgnoreCase))
                    {
                        hasSelectedSurfaceParent = true;
                        activeSurfaceParentSummary = spSum;
                        activeSurfaceParentSpec = pSpec;
                    }
                }
            }

            if (_targetKind == HubEditorTargetKind.Zone && !hasZone)
                _targetKind = hasTrack ? HubEditorTargetKind.Track : HubEditorTargetKind.Slot;
            else if (_targetKind == HubEditorTargetKind.Track && !hasTrack)
                _targetKind = hasZone ? HubEditorTargetKind.Zone : HubEditorTargetKind.Slot;
            else if (_targetKind == HubEditorTargetKind.AttachedSurface && !hasSelectedSurfaceParent)
                _targetKind = hasZone ? HubEditorTargetKind.Zone : (hasTrack ? HubEditorTargetKind.Track : HubEditorTargetKind.Slot);

            // Resolve unified SelectedPlacement across all 4 target kinds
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
            else if (_targetKind == HubEditorTargetKind.Track)
            {
                if (!mirrorRemoteComp && roomLayout != null && !string.IsNullOrEmpty(_selectedPlacementId))
                {
                    var found = roomLayout.FindByPlacementId(_selectedPlacementId);
                    if (found != null && found.Kind == HubPlacementKind.Track)
                    {
                        selectedPlacement = found;
                        _gridCursorPosition = found.LocalPose.Position;
                        _gridCursorEuler = found.LocalPose.EulerAngles;
                        if (activeTrackDesc != null)
                            _trackCursorDistance = activeTrackDesc.ProjectDistance(found.LocalPose.Position, out _);
                    }
                    else
                    {
                        _selectedPlacementId = string.Empty;
                    }
                }
            }
            else if (_targetKind == HubEditorTargetKind.AttachedSurface)
            {
                if (!mirrorRemoteComp && roomLayout != null && !string.IsNullOrEmpty(_selectedPlacementId))
                {
                    var found = roomLayout.FindByPlacementId(_selectedPlacementId);
                    if (found != null && found.Kind == HubPlacementKind.AttachedSurface &&
                        string.Equals(found.ParentPlacementId, _selectedSurfaceParentId, StringComparison.OrdinalIgnoreCase))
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

            // Build or reuse item candidate views & smart-filtered categories (F6: skip O(specs*placements)
            // revalidation during transient Hover / MovePreview / Camera / Category updates).
            string activeTargetIdForCache = _targetKind switch
            {
                HubEditorTargetKind.Zone => activeZoneDesc?.ZoneId ?? string.Empty,
                HubEditorTargetKind.Track => activeTrackDesc?.TrackId ?? string.Empty,
                HubEditorTargetKind.AttachedSurface => _selectedSurfaceParentId ?? string.Empty,
                _ => activeSlotDesc?.SlotId ?? string.Empty
            };
            string cursorPart = selectedPlacement != null
                ? $"{selectedPlacement.PlacementId}:{selectedPlacement.DecorationId}"
                : $"{_gridCursorPosition.X:F2},{_gridCursorPosition.Y:F2},{_gridCursorPosition.Z:F2},{_gridCursorEuler.Y:F0},{_trackCursorDistance:F2}";
            int ownershipVer = _ownership is IVersionedDecorationOwnershipProvider versionedOwn ? versionedOwn.OwnershipVersion : 0;
            string catalogCacheKey = $"{_editSession.HistoryVersion}|{doc.Revision}|{ownershipVer}|{readOnly}|{(byte)_targetKind}|{activeTargetIdForCache}|{cursorPart}|{_filterIncompatibleItems}";

            List<HubEditorCatalogItemView> allCandidates;
            List<string> orderedCategories;

            if (reuseCatalogCache &&
                _cachedAllCandidates != null &&
                _cachedOrderedCategories != null &&
                string.Equals(_cachedCatalogKey, catalogCacheKey, StringComparison.Ordinal))
            {
                allCandidates = _cachedAllCandidates;
                orderedCategories = _cachedOrderedCategories;
            }
            else
            {
                allCandidates = new List<HubEditorCatalogItemView>();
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
                    bool maskCompatible;
                    if (_targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null)
                    {
                        maskCompatible = (spec.PlacementMask & HubPlacementMask.Zone) != 0;
                        tagCompatible = maskCompatible && HubDescriptorHelpers.AnyTagMatches(activeZoneDesc.AllowedTags, spec.Tags);
                    }
                    else if (_targetKind == HubEditorTargetKind.Track && activeTrackDesc != null)
                    {
                        maskCompatible = (spec.PlacementMask & HubPlacementMask.Track) != 0;
                        tagCompatible = maskCompatible && HubDescriptorHelpers.AnyTagMatches(activeTrackDesc.AllowedTags, spec.Tags);
                    }
                    else if (_targetKind == HubEditorTargetKind.AttachedSurface && activeSurfaceParentSpec != null)
                    {
                        maskCompatible = (spec.PlacementMask & HubPlacementMask.AttachedSurface) != 0;
                        tagCompatible = maskCompatible &&
                                        (spec.RequiredSurfaceTags.Count == 0 ||
                                         HubDescriptorHelpers.ContainsTag(spec.RequiredSurfaceTags, activeSurfaceParentSpec.ProvidedSurfaceTag));
                    }
                    else
                    {
                        maskCompatible = (spec.PlacementMask & HubPlacementMask.Slot) != 0;
                        tagCompatible = maskCompatible &&
                                        (activeSlotDesc == null || (activeSlotDesc.IsPlayerEditable && HubDescriptorHelpers.AnyTagMatches(activeSlotDesc.AllowedTags, spec.Tags)));
                    }

                    bool hasActiveFilterTarget =
                        (_targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null) ||
                        (_targetKind == HubEditorTargetKind.Track && activeTrackDesc != null) ||
                        (_targetKind == HubEditorTargetKind.AttachedSurface && activeSurfaceParentSpec != null) ||
                        (_targetKind == HubEditorTargetKind.Slot && activeSlotDesc != null);

                    if (_filterIncompatibleItems && hasActiveFilterTarget && !tagCompatible)
                        continue;

                    bool equipped = selectedPlacement != null &&
                                    string.Equals(selectedPlacement.DecorationId, spec.DecorationId, StringComparison.OrdinalIgnoreCase);

                    bool canPlaceNow = !readOnly && tagCompatible &&
                                       (equipped || ValidateCatalogCandidateForCurrentTarget(spec, doc, roomLayout, activeSlotDesc, activeZoneDesc, activeTrackDesc, selectedPlacement).IsValid);

                    bool isSeasonal = spec.IsSeasonal;

                    allCandidates.Add(new HubEditorCatalogItemView(
                        spec.DecorationId,
                        LocalizeOrFallback($"deco:{spec.DecorationId}", string.IsNullOrEmpty(spec.DisplayName) ? spec.DecorationId : spec.DisplayName),
                        spec.Category,
                        stock.IsUnlocked,
                        stock.IsInfinite,
                        stock.OwnedCount,
                        remaining,
                        tagCompatible,
                        canPlaceNow,
                        equipped,
                        spec.ComplexityCost,
                        isSeasonal));

                    if (!string.IsNullOrWhiteSpace(spec.Category) && activeCategorySet.Add(spec.Category))
                        activeCategories.Add(spec.Category);
                }

                orderedCategories = new List<string>(_allCategories.Count);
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

                _cachedCatalogKey = catalogCacheKey;
                _cachedAllCandidates = allCandidates;
                _cachedOrderedCategories = orderedCategories;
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

            bool allowFlipTarget = _targetKind switch
            {
                HubEditorTargetKind.Zone => activeZoneDesc != null && activeZoneDesc.AllowFlipX,
                HubEditorTargetKind.Track => activeTrackDesc != null && activeTrackDesc.AllowFlipX,
                HubEditorTargetKind.AttachedSurface => true,
                _ => activeSlotDesc == null || activeSlotDesc.AllowFlipX
            };
            bool allowFlipSpec = selectedPlacement == null ||
                                 !_catalog.TryGet(selectedPlacement.DecorationId, out var flipSpec) ||
                                 flipSpec.AllowFlipX;

            HubRotationMode activeRotMode = ResolveActiveRotationMode();

            bool isZoneActive = _targetKind == HubEditorTargetKind.Zone && activeZoneDesc != null;
            bool isTrackActive = _targetKind == HubEditorTargetKind.Track && activeTrackDesc != null;
            bool isSurfaceActive = _targetKind == HubEditorTargetKind.AttachedSurface && hasSelectedSurfaceParent;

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
            else if (isTrackActive)
            {
                coordReadout = $"D {_trackCursorDistance:0.0}m / {activeTrackDesc.Length:0.0}m";
            }
            else if (isSurfaceActive)
            {
                coordReadout = $"台面 X {_gridCursorPosition.X:0.00} · Z {_gridCursorPosition.Z:0.00}";
            }

            bool canStackOnSelected = !readOnly && selectedPlacement != null &&
                                      _catalog.TryGet(selectedPlacement.DecorationId, out var selStackSpec) &&
                                      selStackSpec.ProvidesSurface &&
                                      !(selectedPlacement.Kind == HubPlacementKind.Zone &&
                                        _room.TryGetZone(selectedPlacement.TargetId, out var selStackZone) &&
                                        !selStackZone.AllowStacking);

            string hostName = _hostDisplayNameReader != null ? _hostDisplayNameReader() : string.Empty;

            var trackPlacements = isTrackActive ? BuildTrackOrSurfacePlacements(roomLayout, activeComp, mirrorRemoteComp, HubPlacementKind.Track, activeTrackDesc.TrackId) : new List<HubEditorZonePlacementSummary>();
            var surfacePlacements = isSurfaceActive ? BuildTrackOrSurfacePlacements(roomLayout, activeComp, mirrorRemoteComp, HubPlacementKind.AttachedSurface, _selectedSurfaceParentId) : new List<HubEditorZonePlacementSummary>();

            bool hoverPreviewFlipX = false;
            if (!string.IsNullOrEmpty(_hoveredDecorationId))
            {
                if (isZoneActive)
                {
                    hoverPreviewFlipX = BuildZoneCandidatePose(activeZoneDesc, _hoveredDecorationId, selectedPlacement).FlipX;
                }
                else if ((isTrackActive || isSurfaceActive) && selectedPlacement != null &&
                         selectedPlacement.LocalPose.FlipX &&
                         (!_catalog.TryGet(_hoveredDecorationId, out var hfSpec) || hfSpec.AllowFlipX))
                {
                    // Replacing an existing Track or AttachedSurface item preserves FlipX;
                    // Slot placement ALWAYS uses Identity (FlipX = false), and empty-cursor add uses FlipX = false.
                    hoverPreviewFlipX = true;
                }
            }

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
                canNudgePrimary: !readOnly && ((isZoneActive && selectedPlacement != null) || isTrackActive || isSurfaceActive),
                canNudgeSecondary: !readOnly && ((isZoneActive && selectedPlacement != null) || isSurfaceActive),
                canNudgeVertical: !readOnly && isZoneActive && activeZoneDesc.Orientation == HubZoneOrientation.Volume3D,
                canRotate: !readOnly && activeRotMode != HubRotationMode.Locked && (selectedPlacement != null || isZoneActive || isTrackActive || isSurfaceActive),
                secondaryAxisNegLabel: secNeg,
                secondaryAxisPosLabel: secPos,
                coordinateReadout: coordReadout,
                hasSelectedTrack: hasTrack,
                selectedTrack: trackSummary,
                allTracks: allTracks,
                trackCursorDistance: _trackCursorDistance,
                hasSelectedSurfaceParent: hasSelectedSurfaceParent,
                selectedSurfaceParent: activeSurfaceParentSummary,
                availableSurfaceParents: surfaceParents,
                canStackOnSelectedPlacement: canStackOnSelected,
                hasEditablePersonalSlots: HasAnyPersonalSlotDescriptor(),
                trackPlacements: trackPlacements,
                surfacePlacements: surfacePlacements,
                hoverPreviewFlipX: hoverPreviewFlipX,
                canCycleRotationAxis: !readOnly && activeRotMode == HubRotationMode.Free3D,
                selectedFree3DAxis: _selectedFree3DAxis,
                toastSeverity: _toastSeverity);

            if (notify)
                OnStateChanged?.Invoke(_state);
        }

        private PlacementValidationResult ValidateCatalogCandidateForCurrentTarget(
            DecorationSpec spec,
            HubLayoutDocument doc,
            HubRoomLayout roomLayout,
            HubSlotDescriptor activeSlot,
            HubZoneDescriptor activeZone,
            HubTrackDescriptor activeTrack,
            DecorationPlacement selectedPlacement)
        {
            if (spec == null)
                return PlacementValidationResult.Fail(PlacementFailureReason.UnknownDecoration);

            string previewId = _editSession.GenerateNonCollidingPreviewId(_room.RoomBindingId);

            if (_targetKind == HubEditorTargetKind.Slot && activeSlot != null)
            {
                var cand = new DecorationPlacement(previewId, HubPlacementKind.Slot, activeSlot.SlotId, spec.DecorationId, HubLocalPose.Identity, spec.DefaultVariantId);
                return HubPlacementValidator.ValidatePlacement(_room, doc, _catalog, _ownership, cand, ignorePlacementId: null, allowReplaceOccupiedSlot: true);
            }

            if (_targetKind == HubEditorTargetKind.Zone && activeZone != null)
            {
                HashSet<string> ignoreIds = null;
                if (selectedPlacement != null && selectedPlacement.Kind == HubPlacementKind.Zone &&
                    string.Equals(selectedPlacement.TargetId, activeZone.ZoneId, StringComparison.OrdinalIgnoreCase))
                {
                    ignoreIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HubPlacementValidator.CollectSubtreeIds(roomLayout, selectedPlacement.PlacementId, ignoreIds);
                }
                HubLocalPose pose = BuildZoneCandidatePose(activeZone, spec.DecorationId, selectedPlacement);
                var cand = new DecorationPlacement(previewId, HubPlacementKind.Zone, activeZone.ZoneId, spec.DecorationId, pose, spec.DefaultVariantId);
                return HubPlacementValidator.ValidatePlacementExcludingSet(_room, doc, _catalog, _ownership, cand, ignoreIds, allowReplaceOccupiedSlot: false);
            }

            if (_targetKind == HubEditorTargetKind.Track && activeTrack != null)
            {
                HashSet<string> ignoreIds = null;
                HubLocalPose pose = new HubLocalPose(activeTrack.EvaluatePosition(_trackCursorDistance), _gridCursorEuler, HubVec3.One);
                if (selectedPlacement != null && selectedPlacement.Kind == HubPlacementKind.Track &&
                    string.Equals(selectedPlacement.TargetId, activeTrack.TrackId, StringComparison.OrdinalIgnoreCase))
                {
                    ignoreIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HubPlacementValidator.CollectSubtreeIds(roomLayout, selectedPlacement.PlacementId, ignoreIds);
                    pose = new HubLocalPose(selectedPlacement.LocalPose.Position, selectedPlacement.LocalPose.EulerAngles, HubVec3.One, selectedPlacement.LocalPose.FlipX && spec.AllowFlipX);
                }
                var cand = new DecorationPlacement(previewId, HubPlacementKind.Track, activeTrack.TrackId, spec.DecorationId, pose, spec.DefaultVariantId);
                return HubPlacementValidator.ValidatePlacementExcludingSet(_room, doc, _catalog, _ownership, cand, ignoreIds, allowReplaceOccupiedSlot: false);
            }

            if (_targetKind == HubEditorTargetKind.AttachedSurface && !string.IsNullOrEmpty(_selectedSurfaceParentId))
            {
                HashSet<string> ignoreIds = null;
                HubLocalPose pose = new HubLocalPose(new HubVec3(_gridCursorPosition.X, 0f, _gridCursorPosition.Z), _gridCursorEuler, HubVec3.One);
                if (selectedPlacement != null && selectedPlacement.Kind == HubPlacementKind.AttachedSurface &&
                    string.Equals(selectedPlacement.ParentPlacementId, _selectedSurfaceParentId, StringComparison.OrdinalIgnoreCase))
                {
                    ignoreIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HubPlacementValidator.CollectSubtreeIds(roomLayout, selectedPlacement.PlacementId, ignoreIds);
                    pose = new HubLocalPose(selectedPlacement.LocalPose.Position, selectedPlacement.LocalPose.EulerAngles, HubVec3.One, selectedPlacement.LocalPose.FlipX && spec.AllowFlipX);
                }
                var cand = new DecorationPlacement(previewId, HubPlacementKind.AttachedSurface, string.Empty, spec.DecorationId, pose, spec.DefaultVariantId, _selectedSurfaceParentId);
                return HubPlacementValidator.ValidatePlacementExcludingSet(_room, doc, _catalog, _ownership, cand, ignoreIds, allowReplaceOccupiedSlot: false);
            }

            return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);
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
                HashSet<string> ignoreIds = null;
                if (selectedPlacement != null &&
                    selectedPlacement.Kind == HubPlacementKind.Zone &&
                    string.Equals(selectedPlacement.TargetId, zone.ZoneId, StringComparison.OrdinalIgnoreCase))
                {
                    ignoreIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HubPlacementValidator.CollectSubtreeIds(roomLayout, selectedPlacement.PlacementId, ignoreIds);
                }

                // Uses the EXACT same candidate pose (including FlipX & DefaultVariant) and non-colliding ID as PlaceInActiveZone!
                HubLocalPose candPose = BuildZoneCandidatePose(zone, hovSpec.DecorationId, selectedPlacement);
                var cand = new DecorationPlacement(
                    _editSession.GenerateNonCollidingPreviewId(_room.RoomBindingId),
                    HubPlacementKind.Zone,
                    zone.ZoneId,
                    hovSpec.DecorationId,
                    candPose,
                    hovSpec.DefaultVariantId);
                validation = HubPlacementValidator.ValidatePlacementExcludingSet(_room, doc, _catalog, _ownership, cand, ignoreIds, allowReplaceOccupiedSlot: false);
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
                    string title = ResolveSpecTitle(e.DecorationId);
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
                string title = ResolveSpecTitle(p.DecorationId);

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

        public static string TranslateVariantLabel(string variantId) =>
            (variantId ?? string.Empty).Trim();

        public static string TranslateFestivalLabel(string festivalId) =>
            (festivalId ?? string.Empty).Trim();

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
            PlacementFailureReason.StoreWriteRejected => "存档写入被拒绝",
            PlacementFailureReason.RevisionConflict => "布局已更新，请重新打开编辑",
            PlacementFailureReason.DocumentLimitExceeded => "布局或方案数量超出存档上限",
            PlacementFailureReason.DuplicatePlacementId => "摆件标识重复",
            PlacementFailureReason.InvalidTargetCombination => "目标与父子层级冲突",
            _ => reason.ToString()
        };
    }
}
