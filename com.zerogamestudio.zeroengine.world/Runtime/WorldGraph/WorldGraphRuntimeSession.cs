using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.World.WorldGraph
{
    public sealed class WorldGraphRuntimeSession
    {
        private readonly WorldGraphSO _graph;
        private readonly IWorldCellLoader _loader;
        private readonly IWorldGraphRuntimeActor _actor;
        private readonly IWorldGraphRuntimeLocationStore _locationStore;
        private readonly IWorldCellReadinessService _readinessService;
        private readonly WorldGraphRuntimeSessionOptions _options;
        private readonly Func<DateTimeOffset> _utcNowProvider;

        private WorldStreamingService _streaming;
        private WorldTravelService _travel;
        private WorldNavigationService _navigation;
        private WorldGraphRuntimeSnapshot _snapshot;
        private string _lastFailure;
        private bool _operationInProgress;

        public WorldGraphRuntimeSession(WorldGraphSO graph, IWorldCellLoader loader, IWorldGraphRuntimeActor actor,
            IWorldGraphRuntimeLocationStore locationStore, WorldGraphRuntimeSessionOptions options,
            IWorldCellReadinessService readinessService = null, Func<DateTimeOffset> utcNowProvider = null)
        {
            _graph = graph; _loader = loader; _actor = actor; _locationStore = locationStore;
            _options = options; _readinessService = readinessService; _utcNowProvider = utcNowProvider;
            PublishSnapshot("Unloaded");
        }

        public WorldGraphRuntimeSnapshot Snapshot => _snapshot;

        public IDisposable AcquireCellResidency(string cellId, string reason)
        {
            var id = cellId?.Trim();
            if (string.IsNullOrEmpty(id)) throw new ArgumentException("A world cell ID is required.", nameof(cellId));
            if (_graph?.FindCell(id) == null) throw new ArgumentException($"World cell '{id}' is not part of the active graph.", nameof(cellId));
            if (_streaming == null || _operationInProgress || !string.Equals(_snapshot.RuntimeState, "Exploring", StringComparison.Ordinal))
                throw new InvalidOperationException("World cell residency can only be acquired while the runtime session is stably exploring.");
            var handle = _streaming.AcquireCellPin(id, reason?.Trim());
            PublishSnapshot(_snapshot.RuntimeState);
            return new ResidencyLease(this, handle);
        }

        public async Task<WorldGraphRuntimeSessionResult> EnsureCellLoadedAsync(string sourceCellId, string targetCellId, string boundaryId, CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try
            {
                if (_graph == null || _streaming == null) return Res(WorldGraphRuntimeSessionStatus.NotLoaded);
                if (!string.Equals(_snapshot.RuntimeState, "Exploring", StringComparison.Ordinal)) return Res(WorldGraphRuntimeSessionStatus.Busy);
                string src = sourceCellId?.Trim(), dst = targetCellId?.Trim(), bnd = boundaryId?.Trim();
                if (!string.Equals(_streaming.ActiveCellId, src, StringComparison.Ordinal))
                    return FailExploring(WorldGraphRuntimeSessionStatus.ActiveCellMismatch);
                if (!IsAuthorizedBoundary(src, dst, bnd))
                    return FailExploring(WorldGraphRuntimeSessionStatus.StreamingBoundaryMissing);
                var target = _graph.FindCell(dst);
                if (target == null) return FailExploring(WorldGraphRuntimeSessionStatus.TargetCellMissing);

                PublishSnapshot("StreamingPreparing");
                var sr = await _streaming.EnsureCellLoadedAsync(target.CellId, target.Layers, _options.LoadBoundaryCells, ct);
                SyncNav(_streaming.LoadedCellIds);
                if (!sr.Succeeded) { PublishSnapshot("Exploring", $"{sr.Status}: {sr.Message}"); return Res(MapStream(sr.Status), sr); }
                PublishSnapshot("Exploring");
                return Res(WorldGraphRuntimeSessionStatus.Loaded, sr);
            }
            catch (OperationCanceledException) { SyncNav(_streaming?.LoadedCellIds); return FailExploring(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { SyncNav(_streaming?.LoadedCellIds); PublishSnapshot("Exploring", ex.Message); return Res(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldGraphRuntimeSessionResult> ReconcileActiveWindowAsync(CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try
            {
                if (_graph == null || _streaming == null) return Res(WorldGraphRuntimeSessionStatus.NotLoaded);
                if (!string.Equals(_snapshot.RuntimeState, "Exploring", StringComparison.Ordinal)) return Res(WorldGraphRuntimeSessionStatus.Busy);
                PublishSnapshot("StreamingReconciling");
                var sr = await _streaming.ReconcileActiveWindowAsync(_options.LoadBoundaryCells, ct);
                SyncNav(_streaming.LoadedCellIds);
                if (!sr.Succeeded) { PublishSnapshot("Exploring", $"{sr.Status}: {sr.Message}"); return Res(MapStream(sr.Status), sr); }
                PublishSnapshot("Exploring");
                return Res(WorldGraphRuntimeSessionStatus.Loaded, sr);
            }
            catch (OperationCanceledException) { SyncNav(_streaming?.LoadedCellIds); return FailExploring(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { SyncNav(_streaming?.LoadedCellIds); PublishSnapshot("Exploring", ex.Message); return Res(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldGraphRuntimeSessionResult> LoadStartAsync(CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                var gCheck = ValidateGraph();
                if (!gCheck.Succeeded) { PublishSnapshot("LoadFailed", gCheck.Status.ToString()); await CleanupAsync(); return gCheck; }
                if (!string.IsNullOrWhiteSpace(_options.ExpectedWorldGraphId) && !string.Equals(_graph.WorldGraphId, _options.ExpectedWorldGraphId, StringComparison.Ordinal))
                    return await FailAndCleanupAsync("LoadFailed", WorldGraphRuntimeSessionStatus.GraphMismatch);
                var startCell = _graph.FindCell(_options.StartCellId);
                if (startCell == null) return await FailAndCleanupAsync("LoadFailed", WorldGraphRuntimeSessionStatus.StartCellMissing);
                var startAnchor = _graph.FindAnchor(_options.StartAnchorId);
                if (startAnchor == null || !startCell.ContainsAnchor(startAnchor.AnchorId))
                    return await FailAndCleanupAsync("LoadFailed", WorldGraphRuntimeSessionStatus.StartAnchorMissing);

                EnsureServices();
                PublishSnapshot("Loading");
                var sr = await _streaming.ActivateCellAsync(startCell.CellId, startCell.Layers, _options.LoadBoundaryCells, ct);
                if (!sr.Succeeded) { PublishSnapshot("LoadFailed", sr.Status.ToString()); await CleanupAsync(); return Res(MapStream(sr.Status), sr); }
                SyncNav(sr.LoadedCellIds);
                _graph.TryResolveAnchorPosition(startAnchor.AnchorId, out var startPos, out _);
                if (_actor == null || !_actor.TryPlaceAtAnchor(startCell, startAnchor, startPos))
                {
                    PublishSnapshot("LoadFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAsync();
                    return Res(WorldGraphRuntimeSessionStatus.ActorMissing, sr);
                }
                var loc = RecordLocation(startCell, startAnchor, default);
                PublishSnapshot("Exploring");
                return Res(WorldGraphRuntimeSessionStatus.Loaded, sr, default, loc);
            }
            catch (OperationCanceledException) { PublishSnapshot("Cancelled"); await CleanupAsync(); return Res(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { PublishSnapshot("Failed", ex.Message); await CleanupAsync(); return Res(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldGraphRuntimeSessionResult> TravelAsync(string linkId, string fromAnchorId, CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try
            {
                if (_graph == null || _streaming == null) return FailState("TravelFailed", WorldGraphRuntimeSessionStatus.NotLoaded);
                if (string.IsNullOrWhiteSpace(linkId)) return FailState("TravelFailed", WorldGraphRuntimeSessionStatus.LinkNotFound);
                if (string.IsNullOrWhiteSpace(fromAnchorId)) return FailState("TravelFailed", WorldGraphRuntimeSessionStatus.AnchorNotFound);
                if (_actor == null || !_actor.HasActor) return FailState("TravelFailed", WorldGraphRuntimeSessionStatus.ActorMissing);

                _travel ??= new WorldTravelService(_graph, _streaming);
                PublishSnapshot("TravelPreparing");
                var tr = await _travel.TravelAsync(new WorldTravelRequest(linkId, fromAnchorId), ct);
                if (!tr.Succeeded)
                {
                    PublishSnapshot("TravelFailed", $"{tr.Status}: {tr.Message}");
                    SyncNav(_streaming.LoadedCellIds);
                    if (HasInvalidStreaming()) await CleanupAsync();
                    return Res(MapTravel(tr.Status), default, tr);
                }
                SyncNav(_streaming.LoadedCellIds);
                if (!_actor.TryPlaceAtPosition(tr.Destination))
                {
                    PublishSnapshot("TravelFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAsync();
                    return Res(WorldGraphRuntimeSessionStatus.ActorMissing, default, tr);
                }
                var loc = RecordLocation(_graph.FindCell(tr.Destination.CellId), _graph.FindAnchor(tr.Destination.AnchorId), default);
                PublishSnapshot("Exploring");
                return Res(WorldGraphRuntimeSessionStatus.Traveled, default, tr, loc);
            }
            catch (OperationCanceledException) { SyncNav(_streaming?.LoadedCellIds); PublishSnapshot("Cancelled"); return Res(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { SyncNav(_streaming?.LoadedCellIds); PublishSnapshot("TravelFailed", ex.Message); return Res(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldGraphRuntimeSessionResult> ActivateCellAsync(string sourceCellId, string targetCellId, string boundaryId, CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try
            {
                if (_graph == null || _streaming == null) return FailState("StreamingFailed", WorldGraphRuntimeSessionStatus.NotLoaded);
                if (!string.IsNullOrWhiteSpace(sourceCellId) && _streaming.ActiveCellId != sourceCellId) return FailState("StreamingFailed", WorldGraphRuntimeSessionStatus.ActiveCellMismatch);
                if (!IsAuthorizedBoundary(sourceCellId, targetCellId, boundaryId)) return FailState("StreamingFailed", WorldGraphRuntimeSessionStatus.StreamingBoundaryMissing);
                if (_actor == null || !_actor.HasActor) return FailState("StreamingFailed", WorldGraphRuntimeSessionStatus.ActorMissing);
                var target = _graph.FindCell(targetCellId);
                if (target == null) return FailState("StreamingFailed", WorldGraphRuntimeSessionStatus.TargetCellMissing);

                PublishSnapshot("StreamingActivating");
                var sr = await _streaming.ActivateCellAsync(target.CellId, target.Layers, _options.LoadBoundaryCells, ct);
                if (!sr.Succeeded)
                {
                    PublishSnapshot("StreamingFailed", sr.Status.ToString());
                    SyncNav(_streaming.LoadedCellIds);
                    if (HasInvalidStreaming()) await CleanupAsync();
                    return Res(MapStream(sr.Status), sr);
                }
                SyncNav(sr.LoadedCellIds);
                if (!_actor.HasActor) { PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString()); await CleanupAsync(); return Res(WorldGraphRuntimeSessionStatus.ActorMissing, sr); }
                var loc = RecordLocation(target, null, default);
                PublishSnapshot("Exploring");
                return Res(WorldGraphRuntimeSessionStatus.Loaded, sr, default, loc);
            }
            catch (OperationCanceledException) { SyncNav(_streaming?.LoadedCellIds); PublishSnapshot("Cancelled"); return Res(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { SyncNav(_streaming?.LoadedCellIds); PublishSnapshot("StreamingFailed", ex.Message); return Res(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldGraphRuntimeSessionResult> RestoreAsync(WorldGraphRuntimeLocation location, CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                var gCheck = ValidateGraph();
                if (!gCheck.Succeeded) { PublishSnapshot("RestoreFailed", gCheck.Status.ToString()); return gCheck; }
                if (!location.IsValid || !string.Equals(location.WorldGraphId, _graph.WorldGraphId, StringComparison.Ordinal))
                    return FailState("RestoreFailed", WorldGraphRuntimeSessionStatus.GraphMismatch);
                if (_actor == null || !_actor.HasActor) return FailState("RestoreFailed", WorldGraphRuntimeSessionStatus.ActorMissing);
                var target = _graph.FindCell(location.CellId);
                if (target == null) return await FailAndCleanupAsync("RestoreFailed", WorldGraphRuntimeSessionStatus.TargetCellMissing);

                EnsureServices();
                PublishSnapshot("Restoring");
                var sr = await _streaming.ActivateCellAsync(target.CellId, target.Layers, _options.LoadBoundaryCells, ct);
                if (!sr.Succeeded) { PublishSnapshot("RestoreFailed", sr.Status.ToString()); await CleanupAsync(); return Res(MapStream(sr.Status), sr); }
                SyncNav(sr.LoadedCellIds);
                if (!_actor.TryPlaceAtLocation(target, location))
                {
                    PublishSnapshot("RestoreFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAsync();
                    return Res(WorldGraphRuntimeSessionStatus.ActorMissing, sr);
                }
                var recorded = RecordLocation(target, _graph.FindAnchor(location.AnchorId), location);
                PublishSnapshot("Exploring");
                return Res(WorldGraphRuntimeSessionStatus.Loaded, sr, default, recorded);
            }
            catch (OperationCanceledException) { PublishSnapshot("Cancelled"); await CleanupAsync(); return Res(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { PublishSnapshot("RestoreFailed", ex.Message); await CleanupAsync(); return Res(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }

        public async Task<WorldGraphRuntimeSessionResult> UnloadAsync(CancellationToken ct)
        {
            if (!TryBeginOp()) return BusyResult(ct);
            try { return await UnloadInternalAsync(ct, publishSnapshot: true); }
            finally { _operationInProgress = false; }
        }

        private Task<WorldGraphRuntimeSessionResult> CleanupAsync() => UnloadInternalAsync(CancellationToken.None, publishSnapshot: false);

        private async Task<WorldGraphRuntimeSessionResult> UnloadInternalAsync(CancellationToken ct, bool publishSnapshot)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var unloadRes = await UnloadLoadedCellsAsync();
                if (unloadRes.Status == WorldCellOperationStatus.Cancelled) return Res(WorldGraphRuntimeSessionStatus.Cancelled);
                if (!unloadRes.IsSuccess)
                    return Res(WorldGraphRuntimeSessionStatus.UnloadFailed, exception: new InvalidOperationException(string.IsNullOrWhiteSpace(unloadRes.Message) ? "World graph unload failed." : unloadRes.Message));
                _streaming = null; _travel = null; _navigation = null;
                _locationStore?.Clear();
                if (publishSnapshot) PublishSnapshot("Unloaded");
                return Res(WorldGraphRuntimeSessionStatus.Unloaded);
            }
            catch (OperationCanceledException) { return Res(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { return Res(WorldGraphRuntimeSessionStatus.UnloadFailed, exception: ex); }
        }

        private async Task<WorldCellOperationResult> UnloadLoadedCellsAsync()
        {
            if (_loader == null || _graph == null || _streaming == null || _streaming.LoadedCellIds.Count == 0)
                return WorldCellOperationResult.SucceededResult(null);
            if (_loader is IWorldCellBulkUnloader bulk) return await bulk.UnloadAllAsync(CancellationToken.None);
            foreach (var id in _streaming.LoadedCellIds.ToArray())
            {
                var cell = _graph.FindCell(id);
                if (cell == null) continue;
                var r = await _loader.UnloadCellAsync(cell, CancellationToken.None);
                if (!r.IsSuccess) return r;
            }
            return WorldCellOperationResult.SucceededResult(null);
        }

        private void EnsureServices()
        {
            _streaming ??= new WorldStreamingService(_graph, _loader, _options.MaxLoadedBudgetWeight, _options.MinimumCellResidency, _utcNowProvider, _readinessService);
            _travel ??= new WorldTravelService(_graph, _streaming);
            _navigation ??= new WorldNavigationService(_graph);
        }

        private WorldGraphRuntimeSessionResult ValidateGraph() =>
            _graph == null ? Res(WorldGraphRuntimeSessionStatus.GraphMissing)
            : _loader == null ? Res(WorldGraphRuntimeSessionStatus.StreamingFailed)
            : Res(WorldGraphRuntimeSessionStatus.Loaded);

        private bool IsAuthorizedBoundary(string src, string dst, string boundaryId)
        {
            if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst) || string.IsNullOrWhiteSpace(boundaryId)) return false;
            var cell = _graph?.FindCell(src);
            return cell != null && cell.StreamingBoundaries.Any(b => b != null && b.BoundaryId == boundaryId && b.TargetCellIds != null && b.TargetCellIds.Contains(dst));
        }

        private void SyncNav(IReadOnlyList<string> loadedIds) => _navigation?.ReplaceReadyCells(loadedIds ?? Array.Empty<string>());
        private bool HasInvalidStreaming() => _streaming != null && string.IsNullOrWhiteSpace(_streaming.ActiveCellId) && _streaming.LoadedCellIds.Count > 0;

        private WorldGraphRuntimeLocation RecordLocation(WorldCellDefinition cell, WorldAnchorDefinition anchor, WorldGraphRuntimeLocation fallback)
        {
            if (_graph == null || cell == null) return default;
            var rot = anchor != null ? Quaternion.LookRotation(anchor.CellLocalForward.sqrMagnitude > 0f ? anchor.CellLocalForward.normalized : Vector3.forward, Vector3.up) : Quaternion.identity;
            var localPos = fallback.IsValid ? fallback.CellLocalPosition : anchor?.CellLocalPosition ?? Vector3.zero;
            var localRot = fallback.IsValid ? fallback.CellLocalRotation : rot;
            var worldPos = fallback.IsValid ? fallback.WorldPosition : cell.WorldOrigin + localPos;
            var worldRot = fallback.IsValid ? fallback.WorldRotation : localRot;
            string name = !string.IsNullOrWhiteSpace(anchor?.DisplayName) ? anchor.DisplayName
                : !string.IsNullOrWhiteSpace(cell.DisplayName) ? cell.DisplayName
                : string.IsNullOrWhiteSpace(fallback.LocationName) ? cell.CellId : fallback.LocationName;
            var fb = new WorldGraphRuntimeLocation(_graph.WorldGraphId, _graph.FindRegionIdForCell(cell.CellId), cell.CellId,
                anchor?.AnchorId ?? fallback.AnchorId, name, cell.WorldOrigin, localPos, localRot, worldPos, worldRot);
            var loc = _actor?.CaptureLocation(_graph, cell, anchor, fb) ?? fb;
            if (!loc.IsValid) loc = fb;
            _locationStore?.Save(loc);
            return loc;
        }

        private void PublishSnapshot(string runtimeState, string failure = null)
        {
            if (!string.IsNullOrWhiteSpace(failure)) _lastFailure = failure;
            var loaded = _streaming?.LoadedCellIds ?? Array.Empty<string>();
            var pinned = _streaming == null || loaded.Count == 0 ? (IReadOnlyList<string>)Array.Empty<string>()
                : loaded.Select(id => (id, reasons: _streaming.GetCellPinReasons(id))).Where(x => x.reasons.Count > 0)
                    .Select(x => $"{x.id}: {string.Join(", ", x.reasons)}").ToList();
            _snapshot = new WorldGraphRuntimeSnapshot(_graph?.WorldGraphId, _streaming?.ActiveCellId, loaded, pinned, runtimeState, _lastFailure);
        }

        private void ReleaseCellResidency(IDisposable handle) { handle?.Dispose(); PublishSnapshot(_snapshot.RuntimeState); }
        private bool TryBeginOp() { if (_operationInProgress) return false; _operationInProgress = true; return true; }
        private WorldGraphRuntimeSessionResult BusyResult(CancellationToken ct) => Res(ct.IsCancellationRequested ? WorldGraphRuntimeSessionStatus.Cancelled : WorldGraphRuntimeSessionStatus.Busy);
        private WorldGraphRuntimeSessionResult FailExploring(WorldGraphRuntimeSessionStatus s) => FailState("Exploring", s);
        private WorldGraphRuntimeSessionResult FailState(string state, WorldGraphRuntimeSessionStatus s) { PublishSnapshot(state, s.ToString()); return Res(s); }
        private async Task<WorldGraphRuntimeSessionResult> FailAndCleanupAsync(string state, WorldGraphRuntimeSessionStatus s) { PublishSnapshot(state, s.ToString()); await CleanupAsync(); return Res(s); }

        private static WorldGraphRuntimeSessionStatus MapStream(WorldStreamingResultStatus s) => s switch
        {
            WorldStreamingResultStatus.Busy => WorldGraphRuntimeSessionStatus.Busy,
            WorldStreamingResultStatus.Cancelled => WorldGraphRuntimeSessionStatus.Cancelled,
            WorldStreamingResultStatus.CellNotFound => WorldGraphRuntimeSessionStatus.TargetCellMissing,
            _ => WorldGraphRuntimeSessionStatus.StreamingFailed
        };

        private static WorldGraphRuntimeSessionStatus MapTravel(WorldTravelResultStatus s) => s switch
        {
            WorldTravelResultStatus.LinkNotFound => WorldGraphRuntimeSessionStatus.LinkNotFound,
            WorldTravelResultStatus.AnchorNotFound => WorldGraphRuntimeSessionStatus.AnchorNotFound,
            WorldTravelResultStatus.OriginMismatch => WorldGraphRuntimeSessionStatus.OriginMismatch,
            WorldTravelResultStatus.StreamingFailed => WorldGraphRuntimeSessionStatus.StreamingFailed,
            WorldTravelResultStatus.Busy => WorldGraphRuntimeSessionStatus.Busy,
            WorldTravelResultStatus.Cancelled => WorldGraphRuntimeSessionStatus.Cancelled,
            _ => WorldGraphRuntimeSessionStatus.TravelFailed
        };

        private static WorldGraphRuntimeSessionResult Res(WorldGraphRuntimeSessionStatus status, WorldStreamingResult sr = default,
            WorldTravelResult tr = default, WorldGraphRuntimeLocation loc = default, Exception exception = null) =>
            new(status, sr, tr, loc, exception);

        private sealed class ResidencyLease : IDisposable
        {
            private WorldGraphRuntimeSession _session;
            private IDisposable _handle;
            public ResidencyLease(WorldGraphRuntimeSession session, IDisposable handle) { _session = session; _handle = handle; }
            public void Dispose() { var s = _session; if (s == null) return; var h = _handle; _session = null; _handle = null; s.ReleaseCellResidency(h); }
        }
    }
}
