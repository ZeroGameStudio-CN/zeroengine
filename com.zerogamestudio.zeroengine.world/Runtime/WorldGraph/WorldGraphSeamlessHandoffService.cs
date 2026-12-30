using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.World.WorldGraph
{
    public sealed class WorldGraphSeamlessHandoffService
    {
        private readonly WorldGraphConnectionNetworkSO _network;
        private readonly IWorldGraphRuntimeHost _host;
        private bool _operationInProgress;

        public WorldGraphSeamlessHandoffService(WorldGraphConnectionNetworkSO network, IWorldGraphRuntimeHost host)
        {
            _network = network; _host = host;
        }

        public async Task<WorldGraphHandoffResult> HandoffAsync(WorldGraphHandoffRequest request, CancellationToken cancellationToken)
        {
            if (_operationInProgress) return new(WorldGraphRuntimeSessionStatus.Busy);
            _operationInProgress = true;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_network == null || _host == null
                    || !_network.TryFindByBoundary(request.SourceWorldGraphId, request.SourceCellId, request.SourceBoundaryId, out var conn)
                    || !conn.IsValid)
                    return new(WorldGraphRuntimeSessionStatus.HandoffConnectionMissing);
                if (!conn.IsWalkable) return new(WorldGraphRuntimeSessionStatus.HandoffConnectionNotWalkable, conn);

                var targetLoad = await _host.LoadTargetAsync(conn, cancellationToken);
                if (!targetLoad.Succeeded) return new(WorldGraphRuntimeSessionStatus.HandoffTargetLoadFailed, conn, targetLoad);

                var switchRes = await _host.SwitchActiveGraphAsync(conn, cancellationToken);
                if (!switchRes.Succeeded) return new(WorldGraphRuntimeSessionStatus.HandoffSwitchFailed, conn, targetLoad, switchRes);

                var unloadSrc = await _host.UnloadSourceAsync(conn, CancellationToken.None);
                return unloadSrc.Succeeded
                    ? new(WorldGraphRuntimeSessionStatus.HandoffCompleted, conn, targetLoad, unloadSrc)
                    : new(WorldGraphRuntimeSessionStatus.UnloadFailed, conn, targetLoad, unloadSrc);
            }
            catch (OperationCanceledException) { return new(WorldGraphRuntimeSessionStatus.Cancelled); }
            catch (Exception ex) { return new(WorldGraphRuntimeSessionStatus.Failed, exception: ex); }
            finally { _operationInProgress = false; }
        }
    }
}
