using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.World.WorldGraph
{
    public interface IWorldCellLoader
    {
        Task<WorldCellOperationResult> LoadCellAsync(WorldCellDefinition cell, WorldCellLayer layers, CancellationToken cancellationToken);
        Task<WorldCellOperationResult> UnloadCellAsync(WorldCellDefinition cell, CancellationToken cancellationToken);
    }

    public interface IWorldCellReadinessService
    {
        Task<WorldCellReadinessResult> PrepareCellAsync(WorldCellDefinition cell, WorldCellLayer layers, CancellationToken cancellationToken);
    }

    public interface IWorldCellBulkUnloader
    {
        Task<WorldCellOperationResult> UnloadAllAsync(CancellationToken cancellationToken);
    }

    public interface IWorldGraphRuntimeActor
    {
        bool HasActor { get; }
        bool TryPlaceAtAnchor(WorldCellDefinition cell, WorldAnchorDefinition anchor, WorldPosition resolvedPosition);
        bool TryPlaceAtPosition(WorldPosition position);
        bool TryPlaceAtLocation(WorldCellDefinition cell, WorldGraphRuntimeLocation location);
        WorldGraphRuntimeLocation CaptureLocation(WorldGraphSO graph, WorldCellDefinition cell, WorldAnchorDefinition anchor, WorldGraphRuntimeLocation fallback);
    }

    public interface IWorldGraphRuntimeHost
    {
        string ActiveWorldGraphId { get; }
        Task<WorldGraphRuntimeSessionResult> LoadTargetAsync(WorldGraphConnectionDefinition connection, CancellationToken cancellationToken);
        Task<WorldGraphRuntimeSessionResult> SwitchActiveGraphAsync(WorldGraphConnectionDefinition connection, CancellationToken cancellationToken);
        Task<WorldGraphRuntimeSessionResult> UnloadSourceAsync(WorldGraphConnectionDefinition connection, CancellationToken cancellationToken);
    }

    public interface IWorldGraphRuntimeLocationStore
    {
        void Save(WorldGraphRuntimeLocation location);
        void Clear();
    }
}
