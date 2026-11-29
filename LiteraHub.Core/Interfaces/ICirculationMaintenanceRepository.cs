using LiteraHub.Core.Models;

namespace LiteraHub.Core.Interfaces;

public interface ICirculationMaintenanceRepository
{
    Task<CirculationMaintenanceResult> RunMaintenanceAsync(bool? allocate = null, int batchSize = 50,
        CancellationToken cancellationToken = default);
}
