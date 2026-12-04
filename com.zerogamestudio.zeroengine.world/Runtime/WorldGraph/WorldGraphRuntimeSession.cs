using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.World.WorldGraph
{
    public sealed partial class WorldGraphRuntimeSession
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

        public WorldGraphRuntimeSession(
            WorldGraphSO graph,
            IWorldCellLoader loader,
            IWorldGraphRuntimeActor actor,
            IWorldGraphRuntimeLocationStore locationStore,
            WorldGraphRuntimeSessionOptions options,
            IWorldCellReadinessService readinessService = null,
            Func<DateTimeOffset> utcNowProvider = null)
        {
            _graph = graph;
            _loader = loader;
            _actor = actor;
            _locationStore = locationStore;
            _options = options;
            _readinessService = readinessService;
            _utcNowProvider = utcNowProvider;
            PublishSnapshot("Unloaded");
        }

        public WorldGraphRuntimeSnapshot Snapshot => _snapshot;

        public IDisposable AcquireCellResidency(string cellId, string reason)
        {
            var normalizedCellId = cellId?.Trim();
            if (string.IsNullOrEmpty(normalizedCellId))
            {
                throw new ArgumentException("A world cell ID is required.", nameof(cellId));
            }

            if (_graph?.FindCell(normalizedCellId) == null)
            {
                throw new ArgumentException(
                    $"World cell '{normalizedCellId}' is not part of the active graph.",
                    nameof(cellId));
            }

            if (_streaming == null
                || _operationInProgress
                || !string.Equals(_snapshot.RuntimeState, "Exploring", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "World cell residency can only be acquired while the runtime session is stably exploring.");
            }

            var handle = _streaming.AcquireCellPin(normalizedCellId, reason?.Trim());
            PublishSnapshot(_snapshot.RuntimeState);
            return new RuntimeSessionResidencyLease(this, handle);
        }

        public async Task<WorldGraphRuntimeSessionResult> EnsureCellLoadedAsync(
            string sourceCellId,
            string targetCellId,
            string boundaryId,
            CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                if (_graph == null || _streaming == null)
                {
                    return Result(WorldGraphRuntimeSessionStatus.NotLoaded);
                }

                if (!string.Equals(_snapshot.RuntimeState, "Exploring", StringComparison.Ordinal))
                {
                    return Result(WorldGraphRuntimeSessionStatus.Busy);
                }

                var normalizedSourceCellId = sourceCellId?.Trim();
                var normalizedTargetCellId = targetCellId?.Trim();
                var normalizedBoundaryId = boundaryId?.Trim();

                if (!string.Equals(
                        _streaming.ActiveCellId,
                        normalizedSourceCellId,
                        StringComparison.Ordinal))
                {
                    PublishSnapshot("Exploring", WorldGraphRuntimeSessionStatus.ActiveCellMismatch.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.ActiveCellMismatch);
                }

                if (!IsAuthorizedStreamingBoundary(
                        normalizedSourceCellId,
                        normalizedTargetCellId,
                        normalizedBoundaryId))
                {
                    PublishSnapshot("Exploring", WorldGraphRuntimeSessionStatus.StreamingBoundaryMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.StreamingBoundaryMissing);
                }

                var targetCell = _graph.FindCell(normalizedTargetCellId);
                if (targetCell == null)
                {
                    PublishSnapshot("Exploring", WorldGraphRuntimeSessionStatus.TargetCellMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.TargetCellMissing);
                }

                PublishSnapshot("StreamingPreparing");
                var streamingResult = await _streaming.EnsureCellLoadedAsync(
                    targetCell.CellId,
                    targetCell.Layers,
                    _options.LoadBoundaryCells,
                    cancellationToken);
                SyncNavigationReadyCells(_streaming.LoadedCellIds);

                if (!streamingResult.Succeeded)
                {
                    PublishSnapshot("Exploring", $"{streamingResult.Status}: {streamingResult.Message}");
                    return Result(MapStreamingStatus(streamingResult.Status), streamingResult);
                }

                PublishSnapshot("Exploring");
                return Result(WorldGraphRuntimeSessionStatus.Loaded, streamingResult);
            }
            catch (OperationCanceledException)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("Exploring", WorldGraphRuntimeSessionStatus.Cancelled.ToString());
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("Exploring", ex.Message);
                return Result(WorldGraphRuntimeSessionStatus.Failed, exception: ex);
            }
            finally
            {
                EndWorldOperation();
            }
        }

        /// <summary>
        /// Unloads eligible cells outside the current active window without loading cells,
        /// moving the actor, or changing the active cell.
        /// </summary>
        public async Task<WorldGraphRuntimeSessionResult> ReconcileActiveWindowAsync(
            CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                if (_graph == null || _streaming == null)
                {
                    return Result(WorldGraphRuntimeSessionStatus.NotLoaded);
                }

                if (!string.Equals(_snapshot.RuntimeState, "Exploring", StringComparison.Ordinal))
                {
                    return Result(WorldGraphRuntimeSessionStatus.Busy);
                }

                PublishSnapshot("StreamingReconciling");
                var streamingResult = await _streaming.ReconcileActiveWindowAsync(
                    _options.LoadBoundaryCells,
                    cancellationToken);
                SyncNavigationReadyCells(_streaming.LoadedCellIds);

                if (!streamingResult.Succeeded)
                {
                    PublishSnapshot("Exploring", $"{streamingResult.Status}: {streamingResult.Message}");
                    return Result(MapStreamingStatus(streamingResult.Status), streamingResult);
                }

                PublishSnapshot("Exploring");
                return Result(WorldGraphRuntimeSessionStatus.Loaded, streamingResult);
            }
            catch (OperationCanceledException)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("Exploring", WorldGraphRuntimeSessionStatus.Cancelled.ToString());
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("Exploring", ex.Message);
                return Result(WorldGraphRuntimeSessionStatus.Failed, exception: ex);
            }
            finally
            {
                EndWorldOperation();
            }
        }

        public async Task<WorldGraphRuntimeSessionResult> LoadStartAsync(CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var graphResult = ValidateGraph();
                if (!graphResult.Succeeded)
                {
                    PublishSnapshot("LoadFailed", graphResult.Status.ToString());
                    await CleanupAfterFailureAsync();
                    return graphResult;
                }

                if (!IsExpectedWorldGraph())
                {
                    PublishSnapshot("LoadFailed", WorldGraphRuntimeSessionStatus.GraphMismatch.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.GraphMismatch);
                }

                var startCell = _graph.FindCell(_options.StartCellId);
                if (startCell == null)
                {
                    PublishSnapshot("LoadFailed", WorldGraphRuntimeSessionStatus.StartCellMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.StartCellMissing);
                }

                var startAnchor = _graph.FindAnchor(_options.StartAnchorId);
                if (startAnchor == null || !CellContainsAnchor(startCell, startAnchor))
                {
                    PublishSnapshot("LoadFailed", WorldGraphRuntimeSessionStatus.StartAnchorMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.StartAnchorMissing);
                }

                EnsureRuntimeServices();
                PublishSnapshot("Loading");

                var streamingResult = await _streaming.ActivateCellAsync(
                    startCell.CellId,
                    startCell.Layers,
                    _options.LoadBoundaryCells,
                    cancellationToken);
                if (!streamingResult.Succeeded)
                {
                    PublishSnapshot("LoadFailed", streamingResult.Status.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(MapStreamingStatus(streamingResult.Status), streamingResult);
                }

                SyncNavigationReadyCells(streamingResult);
                var startPosition = ResolveAnchorPosition(startCell, startAnchor);
                if (_actor == null || !_actor.TryPlaceAtAnchor(startCell, startAnchor, startPosition))
                {
                    PublishSnapshot("LoadFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing, streamingResult);
                }

                var location = RecordLocation(startCell, startAnchor, default);
                PublishSnapshot("Exploring");
                return Result(WorldGraphRuntimeSessionStatus.Loaded, streamingResult, default, location);
            }
            catch (OperationCanceledException)
            {
                PublishSnapshot("Cancelled");
                await CleanupAfterFailureAsync();
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                PublishSnapshot("Failed", ex.Message);
                await CleanupAfterFailureAsync();
                return Result(WorldGraphRuntimeSessionStatus.Failed, exception: ex);
            }
            finally
            {
                EndWorldOperation();
            }
        }

        public async Task<WorldGraphRuntimeSessionResult> TravelAsync(
            string linkId,
            string fromAnchorId,
            CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                if (_graph == null || _streaming == null)
                {
                    PublishSnapshot("TravelFailed", WorldGraphRuntimeSessionStatus.NotLoaded.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.NotLoaded);
                }

                if (string.IsNullOrWhiteSpace(linkId))
                {
                    PublishSnapshot("TravelFailed", WorldGraphRuntimeSessionStatus.LinkNotFound.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.LinkNotFound);
                }

                if (string.IsNullOrWhiteSpace(fromAnchorId))
                {
                    PublishSnapshot("TravelFailed", WorldGraphRuntimeSessionStatus.AnchorNotFound.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.AnchorNotFound);
                }

                if (_actor == null || !_actor.HasActor)
                {
                    PublishSnapshot("TravelFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing);
                }

                _travel ??= new WorldTravelService(_graph, _streaming);
                PublishSnapshot("TravelPreparing");
                var travelResult = await _travel.TravelAsync(
                    new WorldTravelRequest(linkId, fromAnchorId),
                    cancellationToken);
                if (!travelResult.Succeeded)
                {
                    PublishSnapshot("TravelFailed", $"{travelResult.Status}: {travelResult.Message}");
                    SyncNavigationReadyCells(_streaming.LoadedCellIds);
                    if (HasInvalidStreamingSession())
                    {
                        await CleanupAfterFailureAsync();
                    }

                    return Result(MapTravelStatus(travelResult.Status), default, travelResult);
                }

                SyncNavigationReadyCells(_streaming.LoadedCellIds);
                if (!_actor.TryPlaceAtPosition(travelResult.Destination))
                {
                    PublishSnapshot("TravelFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing, default, travelResult);
                }

                var cell = _graph.FindCell(travelResult.Destination.CellId);
                var anchor = _graph.FindAnchor(travelResult.Destination.AnchorId);
                var location = RecordLocation(cell, anchor, default);
                PublishSnapshot("Exploring");
                return Result(WorldGraphRuntimeSessionStatus.Traveled, default, travelResult, location);
            }
            catch (OperationCanceledException)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("Cancelled");
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("TravelFailed", ex.Message);
                return Result(WorldGraphRuntimeSessionStatus.Failed, exception: ex);
            }
            finally
            {
                EndWorldOperation();
            }
        }

        public async Task<WorldGraphRuntimeSessionResult> ActivateCellAsync(
            string sourceCellId,
            string targetCellId,
            string boundaryId,
            CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                if (_graph == null || _streaming == null)
                {
                    PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.NotLoaded.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.NotLoaded);
                }

                if (!string.IsNullOrWhiteSpace(sourceCellId) && _streaming.ActiveCellId != sourceCellId)
                {
                    PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.ActiveCellMismatch.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.ActiveCellMismatch);
                }

                if (!IsAuthorizedStreamingBoundary(sourceCellId, targetCellId, boundaryId))
                {
                    PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.StreamingBoundaryMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.StreamingBoundaryMissing);
                }

                if (_actor == null || !_actor.HasActor)
                {
                    PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing);
                }

                var targetCell = _graph.FindCell(targetCellId);
                if (targetCell == null)
                {
                    PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.TargetCellMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.TargetCellMissing);
                }

                PublishSnapshot("StreamingActivating");
                var streamingResult = await _streaming.ActivateCellAsync(
                    targetCell.CellId,
                    targetCell.Layers,
                    _options.LoadBoundaryCells,
                    cancellationToken);
                if (!streamingResult.Succeeded)
                {
                    PublishSnapshot("StreamingFailed", streamingResult.Status.ToString());
                    SyncNavigationReadyCells(_streaming.LoadedCellIds);
                    if (HasInvalidStreamingSession())
                    {
                        await CleanupAfterFailureAsync();
                    }

                    return Result(MapStreamingStatus(streamingResult.Status), streamingResult);
                }

                SyncNavigationReadyCells(streamingResult);
                if (!_actor.HasActor)
                {
                    PublishSnapshot("StreamingFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing, streamingResult);
                }

                var location = RecordLocation(targetCell, null, default);
                PublishSnapshot("Exploring");
                return Result(WorldGraphRuntimeSessionStatus.Loaded, streamingResult, default, location);
            }
            catch (OperationCanceledException)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("Cancelled");
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                SyncNavigationReadyCells(_streaming?.LoadedCellIds);
                PublishSnapshot("StreamingFailed", ex.Message);
                return Result(WorldGraphRuntimeSessionStatus.Failed, exception: ex);
            }
            finally
            {
                EndWorldOperation();
            }
        }

        public async Task<WorldGraphRuntimeSessionResult> RestoreAsync(
            WorldGraphRuntimeLocation location,
            CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var graphResult = ValidateGraph();
                if (!graphResult.Succeeded)
                {
                    PublishSnapshot("RestoreFailed", graphResult.Status.ToString());
                    return graphResult;
                }

                if (!location.IsValid || !string.Equals(location.WorldGraphId, _graph.WorldGraphId, StringComparison.Ordinal))
                {
                    PublishSnapshot("RestoreFailed", WorldGraphRuntimeSessionStatus.GraphMismatch.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.GraphMismatch);
                }

                if (_actor == null || !_actor.HasActor)
                {
                    PublishSnapshot("RestoreFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing);
                }

                var targetCell = _graph.FindCell(location.CellId);
                if (targetCell == null)
                {
                    PublishSnapshot("RestoreFailed", WorldGraphRuntimeSessionStatus.TargetCellMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.TargetCellMissing);
                }

                EnsureRuntimeServices();
                PublishSnapshot("Restoring");

                var streamingResult = await _streaming.ActivateCellAsync(
                    targetCell.CellId,
                    targetCell.Layers,
                    _options.LoadBoundaryCells,
                    cancellationToken);
                if (!streamingResult.Succeeded)
                {
                    PublishSnapshot("RestoreFailed", streamingResult.Status.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(MapStreamingStatus(streamingResult.Status), streamingResult);
                }

                SyncNavigationReadyCells(streamingResult);
                if (!_actor.TryPlaceAtLocation(targetCell, location))
                {
                    PublishSnapshot("RestoreFailed", WorldGraphRuntimeSessionStatus.ActorMissing.ToString());
                    await CleanupAfterFailureAsync();
                    return Result(WorldGraphRuntimeSessionStatus.ActorMissing, streamingResult);
                }

                var recordedLocation = RecordLocation(targetCell, _graph.FindAnchor(location.AnchorId), location);
                PublishSnapshot("Exploring");
                return Result(WorldGraphRuntimeSessionStatus.Loaded, streamingResult, default, recordedLocation);
            }
            catch (OperationCanceledException)
            {
                PublishSnapshot("Cancelled");
                await CleanupAfterFailureAsync();
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                PublishSnapshot("RestoreFailed", ex.Message);
                await CleanupAfterFailureAsync();
                return Result(WorldGraphRuntimeSessionStatus.Failed, exception: ex);
            }
            finally
            {
                EndWorldOperation();
            }
        }
    }
}
