using ChatApp.Core.Settings;

namespace ChatApp.Core.Services;

public interface IEmbeddingIndexMaintenanceService
{
    /// <summary>Raised after every durable checkpoint during a rebuild.</summary>
    event EventHandler<EmbeddingIndexProgress>? ProgressChanged;

    Task RebuildPendingAsync(CancellationToken ct = default);

    /// <summary>Returns the persisted rebuild marker, or null when none exists.</summary>
    Task<EmbeddingReindexState?> GetStateAsync(CancellationToken ct = default);

    /// <summary>Returns a UI-friendly progress snapshot for the persisted marker.</summary>
    Task<EmbeddingIndexProgress?> GetProgressAsync(CancellationToken ct = default);

    /// <summary>
    /// Persists a pending marker for a new profile when the user manually changes
    /// the embedding endpoint/model. Existing completed markers are preserved.
    /// </summary>
    Task<EmbeddingReindexState> MarkPendingAsync(string profile, CancellationToken ct = default);
}
