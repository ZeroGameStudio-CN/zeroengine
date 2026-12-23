using System;
using System.Collections.Generic;

namespace ZeroEngine.HubDecoration
{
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
        public bool HasSelectedSlot { get; }
        public HubEditorSlotSummary SelectedSlot { get; }
        public IReadOnlyList<HubEditorSlotSummary> AllSlots { get; }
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
            bool canVisitorCopyLayout = false)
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
            HasSelectedSlot = hasSelectedSlot;
            SelectedSlot = selectedSlot;
            AllSlots = allSlots ?? Array.Empty<HubEditorSlotSummary>();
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
    /// Headless, pure-C# ViewModel driving all hub decoration editing interactions.
    /// Enforces <see cref="HubAuthorityMode.RemoteReadOnly"/> at the command layer so no UI skin
    /// or caller can mutate or persist layouts while visiting a remote host's base.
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

        private int _selectedSlotIndex;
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
        public int SelectedSlotIndex => _selectedSlotIndex;
        public int SelectedCategoryIndex => _selectedCategoryIndex;
        public string SelectedSlotId => _room != null && _selectedSlotIndex >= 0 && _selectedSlotIndex < _room.Slots.Count
            ? _room.Slots[_selectedSlotIndex].SlotId
            : string.Empty;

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

            // Default-select the first editable personal slot (skip dedicated scenic-only slots when possible).
            _selectedSlotIndex = FindFirstPersonalSlotIndex();
            RebuildState(notify: false);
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
            _selectedSlotIndex = ((index % count) + count) % count;
            _hoveredDecorationId = string.Empty;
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

        public void SelectNextSlot() => StepEditableSlot(+1);
        public void SelectPreviousSlot() => StepEditableSlot(-1);

        private void StepEditableSlot(int direction)
        {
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
            string title = _catalog.TryGet(decorationId, out var spec) && !string.IsNullOrEmpty(spec.DisplayName)
                ? spec.DisplayName
                : decorationId;
            Refresh(result.IsValid ? $"已摆放：{title}" : $"无法摆放：{TranslateFailure(result.Reason)}");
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

            var occ = GetCurrentSlotOccupant();
            if (occ == null) return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var result = _editSession.TryFlipX(_room.RoomBindingId, occ.PlacementId);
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

            var occ = GetCurrentSlotOccupant();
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

            var occ = GetCurrentSlotOccupant();
            if (occ == null) return PlacementValidationResult.Fail(PlacementFailureReason.UnknownTarget);

            var result = _editSession.TryRemove(_room.RoomBindingId, occ.PlacementId);
            Refresh(result.IsValid ? "已收起当前装饰" : TranslateFailure(result.Reason));
            return result;
        }

        public bool Undo()
        {
            if (_editSession.IsReadOnly || !_editSession.Undo())
                return false;
            _hoveredDecorationId = string.Empty;
            Refresh("已撤销");
            return true;
        }

        public bool Redo()
        {
            if (_editSession.IsReadOnly || !_editSession.Redo())
                return false;
            _hoveredDecorationId = string.Empty;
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
                // Persist current active preset slot before switching when using document presets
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
                Refresh($"已切换至{slotDef.DisplayName}");
                return true;
            }

            if (_editSession.WorkingDocument.Presets.ContainsKey(trimmed))
            {
                var applied = _editSession.TryApplyPreset(trimmed);
                if (applied.IsValid)
                {
                    _hoveredDecorationId = string.Empty;
                    Refresh($"已切换至{ResolvePresetDisplayName(trimmed)}");
                    return true;
                }
                return false;
            }

            // First visit to an empty preset slot saves the current layout as a snapshot
            var saved = _editSession.TrySavePreset(trimmed, ResolvePresetDisplayName(trimmed));
            if (saved.IsValid)
            {
                Refresh($"已保存至{ResolvePresetDisplayName(trimmed)}");
                return true;
            }
            return false;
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

        private DecorationPlacement GetCurrentSlotOccupant()
        {
            if (string.IsNullOrEmpty(SelectedSlotId))
                return null;
            return _editSession.WorkingDocument.TryGetRoom(_room.RoomBindingId, out var roomLayout)
                ? roomLayout.FindInSlot(SelectedSlotId)
                : null;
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

            // Build summaries for ALL slots so world-space slot pins & camera navigation always have full spatial data.
            var allSlots = new List<HubEditorSlotSummary>(_room.Slots.Count);
            for (int i = 0; i < _room.Slots.Count; i++)
                allSlots.Add(BuildSlotSummary(i, _room.Slots[i], roomLayout, activeComp, mirrorRemoteComp));

            bool hasSlot = allSlots.Count > 0;
            int clampedSlotIdx = hasSlot ? Math.Max(0, Math.Min(_selectedSlotIndex, allSlots.Count - 1)) : 0;
            HubSlotDescriptor activeSlotDesc = hasSlot ? _room.Slots[clampedSlotIdx] : null;
            HubEditorSlotSummary slotSummary = hasSlot ? allSlots[clampedSlotIdx] : default;
            DecorationPlacement occupant = slotSummary.Occupant;

            // Build item candidate views and compute compatible-only categories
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
                bool tagCompatible = activeSlotDesc == null || HubDescriptorHelpers.AnyTagMatches(activeSlotDesc.AllowedTags, spec.Tags);

                if (_filterIncompatibleItems && activeSlotDesc != null && !tagCompatible)
                    continue;

                bool equipped = occupant != null && string.Equals(occupant.DecorationId, spec.DecorationId, StringComparison.OrdinalIgnoreCase);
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

            // Preserve authored category ordering while omitting empty tabs when smart-filtering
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

            // Build preset views
            var presets = BuildPresetViews(doc);

            bool hasMultipleVariants = occupant != null &&
                                       _catalog.TryGet(occupant.DecorationId, out var occSpec) &&
                                       occSpec.SupportedVariants.Count > 1;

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
                canFlip: !readOnly && occupant != null,
                canCycleVariant: !readOnly && hasMultipleVariants,
                canRemove: !readOnly && occupant != null,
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
                canVisitorCopyLayout: readOnly && _onVisitorCopyLayout != null);

            if (notify)
                OnStateChanged?.Invoke(_state);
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
            PlacementFailureReason.TagMismatch => "此位置无法摆放该类装饰",
            PlacementFailureReason.ComplexityBudgetExceeded => "超出房间负荷上限",
            PlacementFailureReason.MaxRoomPlacementsExceeded => "超出房间数量上限",
            PlacementFailureReason.VariantNotSupported => "暂无其他配色",
            _ => reason.ToString()
        };
    }
}
