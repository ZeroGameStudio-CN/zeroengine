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
        public async Task<WorldGraphRuntimeSessionResult> UnloadAsync(CancellationToken cancellationToken)
        {
            if (!TryBeginWorldOperation())
            {
                return OperationBusyResult(cancellationToken);
            }

            try
            {
                return await UnloadInternalAsync(cancellationToken, publishSnapshot: true);
            }
            finally
            {
                EndWorldOperation();
            }
        }

        private async Task<WorldGraphRuntimeSessionResult> CleanupAfterFailureAsync()
        {
            return await UnloadInternalAsync(CancellationToken.None, publishSnapshot: false);
        }

        private async Task<WorldGraphRuntimeSessionResult> UnloadInternalAsync(
            CancellationToken cancellationToken,
            bool publishSnapshot)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var unloadResult = await UnloadLoadedCellsIgnoringCancellationAsync();
                if (unloadResult.Status == WorldCellOperationStatus.Cancelled)
                {
                    return Result(WorldGraphRuntimeSessionStatus.Cancelled);
                }

                if (!unloadResult.IsSuccess)
                {
                    var message = string.IsNullOrWhiteSpace(unloadResult.Message)
                        ? "World graph unload failed."
                        : unloadResult.Message;
                    return Result(
                        WorldGraphRuntimeSessionStatus.UnloadFailed,
                        exception: new InvalidOperationException(message));
                }

                ResetRuntimeServices();
                _locationStore?.Clear();
                if (publishSnapshot)
                {
                    PublishSnapshot("Unloaded");
                }

                return Result(WorldGraphRuntimeSessionStatus.Unloaded);
            }
            catch (OperationCanceledException)
            {
                return Result(WorldGraphRuntimeSessionStatus.Cancelled);
            }
            catch (Exception ex)
            {
                return Result(WorldGraphRuntimeSessionStatus.UnloadFailed, exception: ex);
            }
        }

        private async Task<WorldCellOperationResult> UnloadLoadedCellsIgnoringCancellationAsync()
        {
            if (_loader == null)
            {
                return WorldCellOperationResult.SucceededResult(null);
            }

            if (_graph == null || _streaming == null || _streaming.LoadedCellIds.Count == 0)
            {
                return WorldCellOperationResult.SucceededResult(null);
            }

            if (_loader is IWorldCellBulkUnloader bulkUnloader)
            {
                return await bulkUnloader.UnloadAllAsync(CancellationToken.None);
            }

            foreach (var cellId in _streaming.LoadedCellIds.ToArray())
            {
                var cell = _graph.FindCell(cellId);
                if (cell == null)
                {
                    continue;
                }

                var unloadResult = await _loader.UnloadCellAsync(cell, CancellationToken.None);
                if (!unloadResult.IsSuccess)
                {
                    return unloadResult;
                }
            }

            return WorldCellOperationResult.SucceededResult(null);
        }

        private void EnsureRuntimeServices()
        {
            _streaming ??= new WorldStreamingService(
                _graph,
                _loader,
                _options.MaxLoadedBudgetWeight,
                _options.MinimumCellResidency,
                _utcNowProvider,
                _readinessService);
            _travel ??= new WorldTravelService(_graph, _streaming);
            _navigation ??= new WorldNavigationService(_graph);
        }

        private void ResetRuntimeServices()
        {
            _streaming = null;
            _travel = null;
            _navigation = null;
        }

        private WorldGraphRuntimeSessionResult ValidateGraph()
        {
            if (_graph == null)
            {
                return Result(WorldGraphRuntimeSessionStatus.GraphMissing);
            }

            if (_loader == null)
            {
                return Result(WorldGraphRuntimeSessionStatus.StreamingFailed);
            }

            return Result(WorldGraphRuntimeSessionStatus.Loaded);
        }

        private bool IsExpectedWorldGraph()
        {
            return string.IsNullOrWhiteSpace(_options.ExpectedWorldGraphId)
                   || string.Equals(_graph.WorldGraphId, _options.ExpectedWorldGraphId, StringComparison.Ordinal);
        }

        private bool IsAuthorizedStreamingBoundary(
            string sourceCellId,
            string targetCellId,
            string boundaryId)
        {
            if (string.IsNullOrWhiteSpace(sourceCellId)
                || string.IsNullOrWhiteSpace(targetCellId)
                || string.IsNullOrWhiteSpace(boundaryId))
            {
                return false;
            }

            var sourceCell = _graph?.FindCell(sourceCellId);
            if (sourceCell == null)
            {
                return false;
            }

            foreach (var boundary in sourceCell.StreamingBoundaries)
            {
                if (boundary == null
                    || boundary.BoundaryId != boundaryId
                    || boundary.TargetCellIds == null)
                {
                    continue;
                }

                foreach (var boundaryTargetCellId in boundary.TargetCellIds)
                {
                    if (boundaryTargetCellId == targetCellId)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void SyncNavigationReadyCells(WorldStreamingResult streamingResult)
        {
            _navigation?.ReplaceReadyCells(streamingResult.LoadedCellIds);
        }

        private void SyncNavigationReadyCells(IReadOnlyList<string> loadedCellIds)
        {
            _navigation?.ReplaceReadyCells(loadedCellIds ?? Array.Empty<string>());
        }

        private bool HasInvalidStreamingSession()
        {
            return _streaming != null
                   && string.IsNullOrWhiteSpace(_streaming.ActiveCellId)
                   && _streaming.LoadedCellIds.Count > 0;
        }

        private WorldGraphRuntimeLocation RecordLocation(
            WorldCellDefinition cell,
            WorldAnchorDefinition anchor,
            WorldGraphRuntimeLocation fallback)
        {
            if (_graph == null || cell == null)
            {
                return default;
            }

            var fallbackLocation = BuildFallbackLocation(cell, anchor, fallback);
            var location = _actor?.CaptureLocation(_graph, cell, anchor, fallbackLocation) ?? fallbackLocation;
            if (!location.IsValid)
            {
                location = fallbackLocation;
            }

            _locationStore?.Save(location);
            return location;
        }

        private WorldGraphRuntimeLocation BuildFallbackLocation(
            WorldCellDefinition cell,
            WorldAnchorDefinition anchor,
            WorldGraphRuntimeLocation fallback)
        {
            var hasFallback = fallback.IsValid;
            var anchorRotation = anchor != null
                ? Quaternion.LookRotation(NormalizedForward(anchor.CellLocalForward), Vector3.up)
                : Quaternion.identity;
            var cellLocalPosition = hasFallback ? fallback.CellLocalPosition : anchor?.CellLocalPosition ?? Vector3.zero;
            var cellLocalRotation = hasFallback ? fallback.CellLocalRotation : anchorRotation;
            var worldPosition = hasFallback ? fallback.WorldPosition : cell.WorldOrigin + cellLocalPosition;
            var worldRotation = hasFallback ? fallback.WorldRotation : cellLocalRotation;
            var locationName = ResolveLocationName(cell, anchor, fallback);

            return new WorldGraphRuntimeLocation(
                _graph.WorldGraphId,
                ResolveRegionId(cell.CellId),
                cell.CellId,
                anchor?.AnchorId ?? fallback.AnchorId,
                locationName,
                cell.WorldOrigin,
                cellLocalPosition,
                cellLocalRotation,
                worldPosition,
                worldRotation);
        }

        private WorldPosition ResolveAnchorPosition(
            WorldCellDefinition cell,
            WorldAnchorDefinition anchor)
        {
            var rotation = Quaternion.LookRotation(
                NormalizedForward(anchor.CellLocalForward),
                Vector3.up);
            return new WorldPosition(
                _graph.WorldGraphId,
                ResolveRegionId(cell.CellId),
                cell.CellId,
                anchor.AnchorId,
                anchor.CellLocalPosition,
                rotation,
                cell.WorldOrigin + anchor.CellLocalPosition,
                rotation);
        }

        private string ResolveRegionId(string cellId)
        {
            if (_graph == null)
            {
                return string.Empty;
            }

            foreach (var region in _graph.Regions)
            {
                if (region == null)
                {
                    continue;
                }

                foreach (var cell in region.Cells)
                {
                    if (cell != null && cell.CellId == cellId)
                    {
                        return region.RegionId;
                    }
                }
            }

            return string.Empty;
        }

        private static string ResolveLocationName(
            WorldCellDefinition cell,
            WorldAnchorDefinition anchor,
            WorldGraphRuntimeLocation fallback)
        {
            if (!string.IsNullOrWhiteSpace(anchor?.DisplayName))
            {
                return anchor.DisplayName;
            }

            if (!string.IsNullOrWhiteSpace(cell.DisplayName))
            {
                return cell.DisplayName;
            }

            return string.IsNullOrWhiteSpace(fallback.LocationName)
                ? cell.CellId
                : fallback.LocationName;
        }

        private void PublishSnapshot(string runtimeState, string failure = null)
        {
            if (!string.IsNullOrWhiteSpace(failure))
            {
                _lastFailure = failure;
            }

            var loadedCellIds = _streaming?.LoadedCellIds ?? Array.Empty<string>();
            _snapshot = new WorldGraphRuntimeSnapshot(
                _graph?.WorldGraphId,
                _streaming?.ActiveCellId,
                loadedCellIds,
                BuildPinnedCellSummaries(loadedCellIds),
                runtimeState,
                _lastFailure);
        }

        private void ReleaseCellResidency(IDisposable handle)
        {
            handle?.Dispose();
            PublishSnapshot(_snapshot.RuntimeState);
        }

        private IReadOnlyList<string> BuildPinnedCellSummaries(IReadOnlyList<string> loadedCellIds)
        {
            if (_streaming == null || loadedCellIds == null || loadedCellIds.Count == 0)
            {
                return Array.Empty<string>();
            }

            var summaries = new List<string>();
            foreach (var cellId in loadedCellIds)
            {
                var reasons = _streaming.GetCellPinReasons(cellId);
                if (reasons.Count == 0)
                {
                    continue;
                }

                summaries.Add($"{cellId}: {string.Join(", ", reasons)}");
            }

            return summaries;
        }

        private bool TryBeginWorldOperation()
        {
            if (_operationInProgress)
            {
                return false;
            }

            _operationInProgress = true;
            return true;
        }

        private void EndWorldOperation()
        {
            _operationInProgress = false;
        }

        private static bool CellContainsAnchor(WorldCellDefinition cell, WorldAnchorDefinition anchor)
        {
            if (cell == null || anchor == null)
            {
                return false;
            }

            foreach (var cellAnchor in cell.Anchors)
            {
                if (cellAnchor != null && cellAnchor.AnchorId == anchor.AnchorId)
                {
                    return true;
                }
            }

            return false;
        }

        private static Vector3 NormalizedForward(Vector3 forward)
        {
            return forward.sqrMagnitude > 0f ? forward.normalized : Vector3.forward;
        }

        private static WorldGraphRuntimeSessionStatus MapStreamingStatus(WorldStreamingResultStatus status)
        {
            return status switch
            {
                WorldStreamingResultStatus.Busy => WorldGraphRuntimeSessionStatus.Busy,
                WorldStreamingResultStatus.Cancelled => WorldGraphRuntimeSessionStatus.Cancelled,
                WorldStreamingResultStatus.CellNotFound => WorldGraphRuntimeSessionStatus.TargetCellMissing,
                _ => WorldGraphRuntimeSessionStatus.StreamingFailed
            };
        }

        private static WorldGraphRuntimeSessionStatus MapTravelStatus(WorldTravelResultStatus status)
        {
            return status switch
            {
                WorldTravelResultStatus.LinkNotFound => WorldGraphRuntimeSessionStatus.LinkNotFound,
                WorldTravelResultStatus.AnchorNotFound => WorldGraphRuntimeSessionStatus.AnchorNotFound,
                WorldTravelResultStatus.OriginMismatch => WorldGraphRuntimeSessionStatus.OriginMismatch,
                WorldTravelResultStatus.StreamingFailed => WorldGraphRuntimeSessionStatus.StreamingFailed,
                WorldTravelResultStatus.Busy => WorldGraphRuntimeSessionStatus.Busy,
                WorldTravelResultStatus.Cancelled => WorldGraphRuntimeSessionStatus.Cancelled,
                _ => WorldGraphRuntimeSessionStatus.TravelFailed
            };
        }

        private WorldGraphRuntimeSessionResult OperationBusyResult(CancellationToken cancellationToken)
        {
            return cancellationToken.IsCancellationRequested
                ? Result(WorldGraphRuntimeSessionStatus.Cancelled)
                : Result(WorldGraphRuntimeSessionStatus.Busy);
        }

        private static WorldGraphRuntimeSessionResult Result(
            WorldGraphRuntimeSessionStatus status,
            WorldStreamingResult streamingResult = default,
            WorldTravelResult travelResult = default,
            WorldGraphRuntimeLocation location = default,
            Exception exception = null)
        {
            return new WorldGraphRuntimeSessionResult(
                status,
                streamingResult,
                travelResult,
                location,
                exception);
        }

        private sealed class RuntimeSessionResidencyLease : IDisposable
        {
            private WorldGraphRuntimeSession _session;
            private IDisposable _handle;

            public RuntimeSessionResidencyLease(
                WorldGraphRuntimeSession session,
                IDisposable handle)
            {
                _session = session;
                _handle = handle;
            }

            public void Dispose()
            {
                var session = _session;
                if (session == null)
                {
                    return;
                }

                var handle = _handle;
                _session = null;
                _handle = null;
                session.ReleaseCellResidency(handle);
            }
        }
    }
}
