namespace ChatApp.Core.Services;

public interface IEmbeddingIndexMaintenanceService
{
    Task RebuildPendingAsync(CancellationToken ct = default);
}
