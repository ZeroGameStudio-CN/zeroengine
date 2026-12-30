using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.World.WorldGraph
{
    public sealed class WorldStreamingService
    {
        private readonly WorldGraphSO _graph;
        private readonly IWorldCellLoader _loader;
        private readonly HashSet<string> _loadedCellSet = new();
        private readonly Dictionary<string, Dictionary<int, string>> _pinReasonsByCell = new();
        private readonly Dictionary<string, DateTimeOffset> _loadedAtUtcByCell = new();
        private readonly Dictionary<string, WorldCellLayer> _loadedLayersByCell = new();
        private readonly List<string> _loadedCellIds = new();
        private readonly int _maxLoadedBudgetWeight;
        private readonly TimeSpan _minimumCellResidency;
        private readonly Func<DateTimeOffset> _utcNowProvider;
        private readonly IWorldCellReadinessService _readinessService;
        private int _nextPinId;
        private bool _operationInProgress;

        public WorldStreamingService(WorldGraphSO graph, IWorldCellLoader loader, int maxLoadedBudgetWeight = int.MaxValue)
            : this(graph, loader, maxLoadedBudgetWeight, TimeSpan.Zero, null) { }

        public WorldStreamingService(WorldGraphSO graph, IWorldCellLoader loader, int maxLoadedBudgetWeight,
            TimeSpan minimumCellResidency, Func<DateTimeOffset> utcNowProvider = null, IWorldCellReadinessService readinessService = null)
        {
            _graph = graph;
            _loader = loader;
            _maxLoadedBudgetWeight = maxLoadedBudgetWeight <= 0 ? int.MaxValue : maxLoadedBudgetWeight;
            _minimumCellResidency = minimumCellResidency <= TimeSpan.Zero ? TimeSpan.Zero : minimumCellResidency;
            _utcNowProvider = utcNowProvider;
            _readinessService = readinessService;
        }

        public string ActiveCellId { get; private set; }
        public IReadOnlyList<string> LoadedCellIds => _loadedCellIds;
        public bool IsCellLoaded(string cellId) => !string.IsNullOrWhiteSpace(cellId) && _loadedCellSet.Contains(cellId);
        public bool IsCellPinned(string cellId) => !string.IsNullOrWhiteSpace(cellId) && _pinReasonsByCell.TryGetValue(cellId, out var pins) && pins.Count > 0;

        public void SetCellPinned(string cellId, bool pinned)
        {
            if (string.IsNullOrWhiteSpace(cellId)) return;
            if (pinned) EnsurePinMap(cellId)[0] = "manual"; else ReleaseCellPin(cellId, 0);
        }

        public IDisposable AcquireCellPin(string cellId, string reason)
        {
            if (string.IsNullOrWhiteSpace(cellId)) return WorldCellResidencyHandle.Empty;
            var pinId = ++_nextPinId;
            EnsurePinMap(cellId)[pinId] = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason;
            return new WorldCellResidencyHandle(this, cellId, pinId);
        }

        public IReadOnlyList<string> GetCellPinReasons(string cellId) =>
            !string.IsNullOrWhiteSpace(cellId) && _pinReasonsByCell.TryGetValue(cellId, out var pins) && pins.Count > 0
                ? new List<string>(pins.Values) : Array.Empty<string>();

        public async Task<WorldStreamingResult> ActivateCellAsync(string cellId, WorldCellLayer layers, bool loadBoundaryCells, CancellationToken cancellationToken)
        {
            if (_operationInProgress) return Result(WorldStreamingResultStatus.Busy, "A world streaming operation is already in progress.");
            _operationInProgress = true;
            try
            {
                var windowRes = BuildRequiredWindow(cellId, loadBoundaryCells, out var required);
                if (!windowRes.Succeeded) return windowRes;
                if (!FitsBudget(required, includeAllLoaded: false, includeProtected: false))
                    return Result(WorldStreamingResultStatus.BudgetExceeded, $"World streaming window for '{cellId}' exceeds loaded budget {_maxLoadedBudgetWeight}.");
                if (!FitsBudget(required, includeAllLoaded: false, includeProtected: true))
                    return Result(WorldStreamingResultStatus.BudgetExceeded, $"World streaming window for '{cellId}' cannot fit loaded budget {_maxLoadedBudgetWeight} until protected resident cells can unload.");

                var (loadRes, newlyLoaded, requiredIds) = await LoadRequiredWindowAsync(cellId, layers, required, cancellationToken);
                if (!loadRes.Succeeded) return loadRes;

                var unloadRes = await UnloadCellsOutsideWindowAsync(requiredIds, cancellationToken);
                if (!unloadRes.Succeeded)
                {
                    if (unloadRes.Status == WorldStreamingResultStatus.Cancelled) await RollbackNewlyLoadedCellsAsync(newlyLoaded);
                    return unloadRes;
                }

                ActiveCellId = cellId;
                return Result(WorldStreamingResultStatus.Succeeded);
            }
            finally { _operationInProgress = false; }
        }

        public Task<WorldStreamingResult> EnsureCellLoadedAsync(string cellId, WorldCellLayer layers, CancellationToken cancellationToken) =>
            EnsureCellLoadedAsync(cellId, layers, loadBoundaryCells: false, cancellationToken);

        public async Task<WorldStreamingResult> EnsureCellLoadedAsync(string cellId, WorldCellLayer layers, bool loadBoundaryCells, CancellationToken cancellationToken)
        {
            if (_operationInProgress) return Result(WorldStreamingResultStatus.Busy, "A world streaming operation is already in progress.");
            _operationInProgress = true;
            try
            {
                var windowRes = BuildRequiredWindow(cellId, loadBoundaryCells, out var required);
                if (!windowRes.Succeeded) return windowRes;
                if (!FitsBudget(required, includeAllLoaded: true, includeProtected: false))
                    return Result(WorldStreamingResultStatus.BudgetExceeded, $"Preparing world cell window for '{cellId}' alongside the current loaded cells exceeds loaded budget {_maxLoadedBudgetWeight}.");

                return (await LoadRequiredWindowAsync(cellId, layers, required, cancellationToken)).Result;
            }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldStreamingResult> ReconcileActiveWindowAsync(bool loadBoundaryCells, CancellationToken cancellationToken)
        {
            if (_operationInProgress) return Result(WorldStreamingResultStatus.Busy, "A world streaming operation is already in progress.");
            _operationInProgress = true;
            try
            {
                if (cancellationToken.IsCancellationRequested) return Result(WorldStreamingResultStatus.Cancelled, "World cell reconciliation was cancelled.");
                if (string.IsNullOrWhiteSpace(ActiveCellId)) return Result(WorldStreamingResultStatus.CellNotFound, "World streaming has no active cell to reconcile.");
                var windowRes = BuildRequiredWindow(ActiveCellId, loadBoundaryCells, out var required);
                if (!windowRes.Succeeded) return windowRes;
                return await UnloadCellsOutsideWindowAsync(new HashSet<string>(required.Select(c => c.CellId)), cancellationToken);
            }
            finally { _operationInProgress = false; }
        }

        private async Task<(WorldStreamingResult Result, List<string> NewlyLoaded, HashSet<string> RequiredIds)> LoadRequiredWindowAsync(
            string targetCellId, WorldCellLayer targetLayers, List<WorldCellDefinition> required, CancellationToken ct)
        {
            var loadedBefore = new HashSet<string>(_loadedCellSet);
            var newlyLoaded = new List<string>();
            var requiredIds = new HashSet<string>();
            foreach (var cell in required)
            {
                var reqLayers = string.Equals(cell.CellId, targetCellId, StringComparison.Ordinal) ? targetLayers : cell.Layers;
                var loadRes = await EnsureCellLoadedInternalAsync(cell.CellId, reqLayers, ct);
                if (!loadRes.Succeeded) { await RollbackNewlyLoadedCellsAsync(newlyLoaded); return (loadRes, newlyLoaded, requiredIds); }
                if (!loadedBefore.Contains(cell.CellId)) newlyLoaded.Add(cell.CellId);
                requiredIds.Add(cell.CellId);
            }
            return (Result(WorldStreamingResultStatus.Succeeded), newlyLoaded, requiredIds);
        }

        private async Task<WorldStreamingResult> EnsureCellLoadedInternalAsync(string cellId, WorldCellLayer layers, CancellationToken ct)
        {
            if (_graph == null) return Result(WorldStreamingResultStatus.GraphMissing, "WorldGraph is missing.");
            if (_loader == null) return Result(WorldStreamingResultStatus.LoaderFailed, "World cell loader is missing.");
            if (ct.IsCancellationRequested) return Result(WorldStreamingResultStatus.Cancelled, "World cell load was cancelled.");
            var cell = _graph.FindCell(cellId);
            if (cell == null) return Result(WorldStreamingResultStatus.CellNotFound, $"World cell '{cellId}' was not found.");

            var resolved = ResolveLayerMask(cell, layers);
            if (IsCellLoaded(cellId))
            {
                if (_loadedLayersByCell.TryGetValue(cellId, out var loadedLayers) && loadedLayers == resolved)
                    return Result(WorldStreamingResultStatus.Succeeded);
                return Result(WorldStreamingResultStatus.LayerMismatch,
                    $"World cell '{cellId}' is already loaded with layers '{loadedLayers}' and cannot satisfy requested layers '{resolved}' without an explicit reload.");
            }

            try
            {
                var op = await _loader.LoadCellAsync(cell, resolved, ct);
                if (op.Status == WorldCellOperationStatus.Cancelled) return await RollbackUncommittedAsync(cell, WorldStreamingResultStatus.Cancelled, op.Message);
                if (!op.IsSuccess) return await RollbackUncommittedAsync(cell, WorldStreamingResultStatus.LoaderFailed, op.Message);

                var readiness = await PrepareReadinessAsync(cell, resolved, ct);
                if (!readiness.IsSuccess)
                    return await RollbackUncommittedAsync(cell, readiness.Status == WorldCellReadinessStatus.Cancelled ? WorldStreamingResultStatus.Cancelled : WorldStreamingResultStatus.ReadinessFailed, readiness.Message);
                if (ct.IsCancellationRequested)
                    return await RollbackUncommittedAsync(cell, WorldStreamingResultStatus.Cancelled, "World cell load was cancelled after readiness completed.");
            }
            catch (OperationCanceledException) { return await RollbackUncommittedAsync(cell, WorldStreamingResultStatus.Cancelled, "World cell load was cancelled."); }
            catch (Exception ex) { return await RollbackUncommittedAsync(cell, WorldStreamingResultStatus.LoaderFailed, ex.Message); }

            if (_loadedCellSet.Add(cellId))
            {
                _loadedCellIds.Add(cellId);
                _loadedAtUtcByCell[cellId] = UtcNow();
                _loadedLayersByCell[cellId] = resolved;
            }
            return Result(WorldStreamingResultStatus.Succeeded);
        }

        private async Task<WorldCellReadinessResult> PrepareReadinessAsync(WorldCellDefinition cell, WorldCellLayer layers, CancellationToken ct)
        {
            if (_readinessService == null) return WorldCellReadinessResult.SucceededResult(cell.CellId);
            if (ct.IsCancellationRequested) return WorldCellReadinessResult.Cancelled(cell.CellId, "World cell readiness was cancelled.");
            try { return await _readinessService.PrepareCellAsync(cell, layers, ct); }
            catch (OperationCanceledException) { return WorldCellReadinessResult.Cancelled(cell.CellId, "World cell readiness was cancelled."); }
            catch (Exception ex) { return WorldCellReadinessResult.Failed(cell.CellId, ex.Message); }
        }

        private async Task<WorldStreamingResult> RollbackUncommittedAsync(WorldCellDefinition cell, WorldStreamingResultStatus status, string message)
        {
            WorldCellOperationResult rb;
            if (_loader == null || cell == null) rb = WorldCellOperationResult.Failed(cell?.CellId, "World cell rollback requires a loader and cell definition.");
            else try { rb = await _loader.UnloadCellAsync(cell, CancellationToken.None); } catch (Exception ex) { rb = WorldCellOperationResult.Failed(cell.CellId, ex.Message); }
            if (rb.IsSuccess) return Result(status, message);
            var rbMsg = string.IsNullOrWhiteSpace(rb.Message) ? "The loader did not release the unready world cell." : rb.Message;
            var primary = string.IsNullOrWhiteSpace(message) ? status.ToString() : message;
            return Result(WorldStreamingResultStatus.RollbackFailed, $"{primary} Rollback failed for world cell '{cell?.CellId}': {rbMsg}");
        }

        private async Task RollbackNewlyLoadedCellsAsync(IReadOnlyList<string> newlyLoaded)
        {
            if (_loader == null || newlyLoaded.Count == 0) return;
            for (int i = newlyLoaded.Count - 1; i >= 0; i--)
            {
                var id = newlyLoaded[i];
                var cell = _graph.FindCell(id);
                if (cell == null) { RemoveLoadedCell(id); continue; }
                try { if ((await _loader.UnloadCellAsync(cell, CancellationToken.None)).IsSuccess) RemoveLoadedCell(id); }
                catch { /* Best-effort rollback; keep state for retry. */ }
            }
        }

        private WorldStreamingResult BuildRequiredWindow(string cellId, bool loadBoundaryCells, out List<WorldCellDefinition> required)
        {
            var list = new List<WorldCellDefinition>();
            required = list;
            if (_graph == null) return Result(WorldStreamingResultStatus.GraphMissing, "WorldGraph is missing.");
            var active = _graph.FindCell(cellId);
            if (active == null) return Result(WorldStreamingResultStatus.CellNotFound, $"World cell '{cellId}' was not found.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Add(WorldCellDefinition c) { if (c != null && seen.Add(c.CellId)) list.Add(c); }
            Add(active);

            if (loadBoundaryCells)
            {
                foreach (var b in active.StreamingBoundaries.Where(x => x != null))
                foreach (var targetId in b.TargetCellIds)
                {
                    var target = _graph.FindCell(targetId);
                    if (target == null) return Result(WorldStreamingResultStatus.CellNotFound, $"World boundary target cell '{targetId}' was not found.");
                    Add(target);
                }
                foreach (var link in _graph.TravelLinks.Where(l => l != null && l.TravelMode == WorldTravelMode.SeamlessWalk))
                {
                    var from = _graph.FindCellContainingAnchor(link.FromAnchorId);
                    var to = _graph.FindCellContainingAnchor(link.ToAnchorId);
                    if (from == null || to == null) continue;
                    if (from.CellId == active.CellId) Add(to);
                    else if (link.Bidirectional && to.CellId == active.CellId) Add(from);
                }
            }

            foreach (var pinnedId in _pinReasonsByCell.Keys)
                if (IsCellLoaded(pinnedId)) Add(_graph.FindCell(pinnedId));
            return Result(WorldStreamingResultStatus.Succeeded);
        }

        private async Task<WorldStreamingResult> UnloadCellsOutsideWindowAsync(HashSet<string> requiredIds, CancellationToken ct)
        {
            if (_loader == null) return Result(WorldStreamingResultStatus.LoaderFailed, "World cell loader is missing.");
            foreach (var id in _loadedCellIds.ToArray())
            {
                if (requiredIds.Contains(id) || IsProtectedResidentCell(id)) continue;
                if (ct.IsCancellationRequested) return Result(WorldStreamingResultStatus.Cancelled, "World cell unload was cancelled.");
                var cell = _graph.FindCell(id);
                if (cell == null) { RemoveLoadedCell(id); continue; }
                WorldCellOperationResult op;
                try { op = await _loader.UnloadCellAsync(cell, ct); }
                catch (OperationCanceledException) { return Result(WorldStreamingResultStatus.Cancelled, "World cell unload was cancelled."); }
                catch (Exception ex) { return Result(WorldStreamingResultStatus.LoaderFailed, ex.Message); }
                if (op.Status == WorldCellOperationStatus.Cancelled) return Result(WorldStreamingResultStatus.Cancelled, op.Message);
                if (!op.IsSuccess) return Result(WorldStreamingResultStatus.LoaderFailed, op.Message);
                RemoveLoadedCell(id);
            }
            return Result(WorldStreamingResultStatus.Succeeded);
        }

        private bool FitsBudget(IReadOnlyList<WorldCellDefinition> required, bool includeAllLoaded, bool includeProtected)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            if (includeAllLoaded)
            {
                foreach (var id in _loadedCellIds)
                {
                    var cell = _graph.FindCell(id);
                    if (cell == null) return false;
                    if (ids.Add(id) && (total += Math.Max(1, cell.BudgetWeight)) > _maxLoadedBudgetWeight) return false;
                }
            }
            foreach (var cell in required)
                if (ids.Add(cell.CellId) && (total += Math.Max(1, cell.BudgetWeight)) > _maxLoadedBudgetWeight) return false;
            if (includeProtected)
            {
                foreach (var id in _loadedCellIds)
                {
                    if (ids.Contains(id) || !IsProtectedResidentCell(id)) continue;
                    var cell = _graph.FindCell(id);
                    if (cell != null && ids.Add(id) && (total += Math.Max(1, cell.BudgetWeight)) > _maxLoadedBudgetWeight) return false;
                }
            }
            return total <= _maxLoadedBudgetWeight;
        }

        private static WorldCellLayer ResolveLayerMask(WorldCellDefinition cell, WorldCellLayer requested)
        {
            var authored = cell.Layers == WorldCellLayer.None ? WorldCellLayer.All : cell.Layers;
            if (requested == WorldCellLayer.None || requested == WorldCellLayer.All) return authored;
            var masked = authored & requested;
            return masked == WorldCellLayer.None ? authored : masked;
        }

        private void RemoveLoadedCell(string cellId)
        {
            _loadedCellSet.Remove(cellId); _loadedCellIds.Remove(cellId);
            _loadedAtUtcByCell.Remove(cellId); _loadedLayersByCell.Remove(cellId);
            if (ActiveCellId == cellId) ActiveCellId = null;
        }

        private bool IsProtectedResidentCell(string cellId) =>
            IsCellPinned(cellId) || (_minimumCellResidency != TimeSpan.Zero && _loadedAtUtcByCell.TryGetValue(cellId, out var at) && UtcNow() - at < _minimumCellResidency);
        private DateTimeOffset UtcNow() => _utcNowProvider != null ? _utcNowProvider() : DateTimeOffset.UtcNow;
        private Dictionary<int, string> EnsurePinMap(string cellId) => _pinReasonsByCell.TryGetValue(cellId, out var pins) ? pins : (_pinReasonsByCell[cellId] = new());

        private void ReleaseCellPin(string cellId, int pinId)
        {
            if (_pinReasonsByCell.TryGetValue(cellId, out var pins) && pins.Remove(pinId) && pins.Count == 0)
                _pinReasonsByCell.Remove(cellId);
        }

        private WorldStreamingResult Result(WorldStreamingResultStatus status, string message = null) =>
            new(status, ActiveCellId, _loadedCellIds.ToArray(), message);

        private sealed class WorldCellResidencyHandle : IDisposable
        {
            public static readonly IDisposable Empty = new WorldCellResidencyHandle(null, null, -1);
            private WorldStreamingService _owner;
            private readonly string _cellId;
            private readonly int _pinId;
            public WorldCellResidencyHandle(WorldStreamingService owner, string cellId, int pinId) { _owner = owner; _cellId = cellId; _pinId = pinId; }
            public void Dispose() { var o = _owner; if (o == null) return; _owner = null; o.ReleaseCellPin(_cellId, _pinId); }
        }
    }
}
