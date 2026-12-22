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

        public HubEditorSlotSummary(
            int index,
            int totalCount,
            string slotId,
            string displayName,
            HubSlotFestivalPolicy festivalPolicy,
            DecorationPlacement occupant,
            bool isSuspendedByFestival,
            string blockingFestivalId,
            HubVec3 anchorLocalPosition)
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
            bool isEquippedInSelectedSlot)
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
        public bool HasSelectedSlot { get; }
        public HubEditorSlotSummary SelectedSlot { get; }
        public IReadOnlyList<string> Categories { get; }
        public int SelectedCategoryIndex { get; }
        public IReadOnlyList<HubEditorCatalogItemView> VisibleItems { get; }
        public IReadOnlyList<HubEditorQuickAction> QuickActions { get; }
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
            string toastMessage)
        {
            RoomBindingId = roomBindingId ?? string.Empty;
            IsReadOnly = isReadOnly;
            PlacedCount = placedCount;
            MaxPlacementCount = maxPlacementCount;
            BudgetUsed = budgetUsed;
            MaxComplexityBudget = maxComplexityBudget;
            Revision = revision;
            FestivalOverlayMode = festivalOverlayMode;
            HasSelectedSlot = hasSelectedSlot;
            SelectedSlot = selectedSlot;
            Categories = categories ?? Array.Empty<string>();
            SelectedCategoryIndex = selectedCategoryIndex;
            VisibleItems = visibleItems ?? Array.Empty<HubEditorCatalogItemView>();
            QuickActions = quickActions ?? Array.Empty<HubEditorQuickAction>();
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
        private readonly List<string> _categories = new List<string>();
        private readonly List<HubEditorQuickAction> _quickActions = new List<HubEditorQuickAction>();
        private readonly string _allCategoryLabel;

        private int _selectedSlotIndex;
        private int _selectedCategoryIndex;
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
            IReadOnlyList<string> explicitCategories = null)
        {
            _room = room ?? throw new ArgumentNullException(nameof(room));
            _editSession = editSession ?? throw new ArgumentNullException(nameof(editSession));
            _catalog = catalog ?? new HubDecorationCatalog(Array.Empty<DecorationSpec>());
            _ownership = ownership ?? UnlockAllDecorationOwnershipProvider.Instance;
            _compositionReader = compositionReader;
            _onCommit = onCommit;
            _onRequestClose = onRequestClose;
            _allCategoryLabel = string.IsNullOrWhiteSpace(allCategoryLabel) ? "全部" : allCategoryLabel.Trim();

            BuildCategories(explicitCategories);
            if (quickActions != null)
            {
                for (int i = 0; i < quickActions.Count; i++)
                {
                    if (quickActions[i] != null)
                        _quickActions.Add(quickActions[i]);
                }
            }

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
            RebuildState(notify: true);
        }

        public void SelectNextSlot() => SelectSlotByIndex(_selectedSlotIndex + 1);
        public void SelectPreviousSlot() => SelectSlotByIndex(_selectedSlotIndex - 1);

        public void SelectCategory(int categoryIndex)
        {
            if (_categories.Count == 0)
                return;
            _selectedCategoryIndex = Math.Max(0, Math.Min(categoryIndex, _categories.Count - 1));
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
            Refresh(result.IsValid ? "已水平翻转装饰" : TranslateFailure(result.Reason));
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
                Refresh("该装饰暂无其他配色变体");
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
            Refresh(result.IsValid ? $"已切换配色：{nextVariant}" : TranslateFailure(result.Reason));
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
            Refresh(result.IsValid ? "已移除当前槽位装饰" : TranslateFailure(result.Reason));
            return result;
        }

        public bool Undo()
        {
            if (_editSession.IsReadOnly || !_editSession.Undo())
                return false;
            Refresh("已撤销上一步");
            return true;
        }

        public bool Redo()
        {
            if (_editSession.IsReadOnly || !_editSession.Redo())
                return false;
            Refresh("已重做操作");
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
                HubFestivalOverlayMode.Off => "关闭节日叠层",
                _ => "节日与个人混搭"
            };
            Refresh(result.IsValid ? $"节日融合模式：{label}" : TranslateFailure(result.Reason));
            return result;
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
                    Refresh("房主基地只读模式，禁止修改");
                    return false;
                }
                act.Invoke?.Invoke();
                return true;
            }
            return false;
        }

        public bool CommitAndClose()
        {
            if (_editSession.IsReadOnly)
            {
                Refresh("房主基地只读模式，禁止写档");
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

        private void BuildCategories(IReadOnlyList<string> explicitCategories)
        {
            _categories.Clear();
            _categories.Add(_allCategoryLabel);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _allCategoryLabel };

            if (explicitCategories != null && explicitCategories.Count > 0)
            {
                for (int i = 0; i < explicitCategories.Count; i++)
                {
                    string c = (explicitCategories[i] ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(c) && seen.Add(c))
                        _categories.Add(c);
                }
                return;
            }

            var items = _catalog.Definitions;
            for (int i = 0; i < items.Count; i++)
            {
                string c = (items[i].Category ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(c) && seen.Add(c))
                    _categories.Add(c);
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

            bool hasSlot = _room.Slots.Count > 0;
            HubSlotDescriptor activeSlot = hasSlot
                ? _room.Slots[Math.Max(0, Math.Min(_selectedSlotIndex, _room.Slots.Count - 1))]
                : null;

            DecorationPlacement occupant = null;
            if (activeSlot != null)
            {
                if (mirrorRemoteComp)
                {
                    for (int i = 0; i < activeComp.Entries.Count; i++)
                    {
                        var e = activeComp.Entries[i];
                        if (e.Kind == HubPlacementKind.Slot &&
                            string.Equals(e.TargetId, activeSlot.SlotId, StringComparison.OrdinalIgnoreCase))
                        {
                            occupant = new DecorationPlacement(e.InstanceKey, e.Kind, e.TargetId, e.DecorationId, e.LocalPose, e.VariantId);
                            break;
                        }
                    }
                }
                else if (roomLayout != null)
                {
                    occupant = roomLayout.FindInSlot(activeSlot.SlotId);
                }
            }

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

            var slotSummary = activeSlot != null
                ? new HubEditorSlotSummary(
                    _selectedSlotIndex,
                    _room.Slots.Count,
                    activeSlot.SlotId,
                    activeSlot.DisplayName,
                    activeSlot.FestivalPolicy,
                    occupant,
                    suspended,
                    blockingFestival,
                    activeSlot.AnchorLocalPosition)
                : default;

            // Build filtered catalog list
            var visible = new List<HubEditorCatalogItemView>();
            bool allCat = _selectedCategoryIndex == 0 || _selectedCategoryIndex >= _categories.Count;
            string activeCat = !allCat ? _categories[_selectedCategoryIndex] : string.Empty;

            var specs = _catalog.Definitions;
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (spec == null) continue;
                if (!allCat && !string.Equals(spec.Category, activeCat, StringComparison.OrdinalIgnoreCase))
                    continue;

                DecorationStockInfo stock = _ownership.GetStock(spec.DecorationId);
                int usedGlobal = doc.CountGlobalPlacements(spec.DecorationId);
                int remaining = stock.IsInfinite ? int.MaxValue : Math.Max(0, stock.OwnedCount - usedGlobal);
                bool tagCompatible = activeSlot == null || HubDescriptorHelpers.AnyTagMatches(activeSlot.AllowedTags, spec.Tags);
                bool equipped = occupant != null && string.Equals(occupant.DecorationId, spec.DecorationId, StringComparison.OrdinalIgnoreCase);
                bool hasStockForPlace = stock.IsUnlocked && (stock.IsInfinite || remaining > 0 || equipped);

                visible.Add(new HubEditorCatalogItemView(
                    spec.DecorationId,
                    string.IsNullOrEmpty(spec.DisplayName) ? spec.DecorationId : spec.DisplayName,
                    spec.Category,
                    stock.IsUnlocked,
                    stock.IsInfinite,
                    stock.OwnedCount,
                    remaining,
                    tagCompatible,
                    !readOnly && hasStockForPlace && tagCompatible,
                    equipped));
            }

            bool hasMultipleVariants = occupant != null &&
                                       _catalog.TryGet(occupant.DecorationId, out var occSpec) &&
                                       occSpec.SupportedVariants.Count > 1;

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
                _categories,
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
                toastMessage: _toastMessage);

            if (notify)
                OnStateChanged?.Invoke(_state);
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

        public static string TranslateFailure(PlacementFailureReason reason) => reason switch
        {
            PlacementFailureReason.ReadOnlyAuthority => "房主基地只读模式",
            PlacementFailureReason.InsufficientStock => "库存不足或尚未解锁",
            PlacementFailureReason.TagMismatch => "品类不匹配当前槽位",
            PlacementFailureReason.ComplexityBudgetExceeded => "超出房间装饰复杂度上限",
            PlacementFailureReason.MaxRoomPlacementsExceeded => "超出房间摆放数量上限",
            PlacementFailureReason.VariantNotSupported => "当前装饰无其他配色",
            _ => reason.ToString()
        };
    }
}
