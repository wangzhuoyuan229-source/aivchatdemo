using System.Text.Json;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatApp.AI.SemanticKernel;

/// <summary>Incrementally rebuilds persisted knowledge and memory vectors after an embedding-profile upgrade.</summary>
public sealed class EmbeddingIndexMaintenanceService : IEmbeddingIndexMaintenanceService
{
    private const int BatchSize = 40;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDbContextFactory<AppDbContext> _factory;
    private readonly IConfigurationService _configuration;
    private readonly IEmbeddingService _embedding;
    private readonly IVectorStore _vectors;
    private readonly ILogger<EmbeddingIndexMaintenanceService> _logger;
    private readonly SemaphoreSlim _runGate = new(1, 1);

    public EmbeddingIndexMaintenanceService(
        IDbContextFactory<AppDbContext> factory,
        IConfigurationService configuration,
        IEmbeddingService embedding,
        IVectorStore vectors,
        ILogger<EmbeddingIndexMaintenanceService> logger)
    {
        _factory = factory;
        _configuration = configuration;
        _embedding = embedding;
        _vectors = vectors;
        _logger = logger;
    }

    public event EventHandler<EmbeddingIndexProgress>? ProgressChanged;

    public async Task RebuildPendingAsync(CancellationToken ct = default)
    {
        await _runGate.WaitAsync(ct);
        try
        {
            var state = await LoadStateAsync(ct);
            if (state is null || state.Completed) return;

            var settings = await _configuration.LoadAsync(ct);
            if (string.IsNullOrWhiteSpace(settings.EmbeddingModel) ||
                string.IsNullOrWhiteSpace(settings.ResolveEmbeddingApiKey()))
            {
                _logger.LogInformation("Embedding reindex remains pending until the provider is configured.");
                return;
            }

            var profile = EmbeddingProfile.CreateFingerprint(settings);
            if (!string.Equals(state.Profile, profile, StringComparison.Ordinal))
            {
                state = new EmbeddingReindexState { Profile = profile };
                await SaveStateAsync(state, ct);
            }

            if (!state.KnowledgeCompleted)
                await RebuildKnowledgeAsync(state, ct);
            if (!state.MemoryCompleted)
                await RebuildMemoryAsync(state, ct);

            state.Completed = state.KnowledgeCompleted && state.MemoryCompleted;
            await SaveStateAsync(state, ct);
            await PublishProgressAsync(state, ct);
            if (state.Completed)
                _logger.LogInformation("Embedding reindex completed for profile {Profile}.", state.Profile[..12]);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Embedding reindex paused and will resume later.");
        }
        finally
        {
            _runGate.Release();
        }
    }

    private async Task RebuildKnowledgeAsync(EmbeddingReindexState state, CancellationToken ct)
    {
        while (true)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var batch = await (
                    from chunk in db.KnowledgeChunks.AsNoTracking()
                    join document in db.KnowledgeDocuments.AsNoTracking() on chunk.DocumentId equals document.Id
                    where chunk.Id > state.KnowledgeCursor
                    orderby chunk.Id
                    select new { chunk.Id, chunk.ExternalId, chunk.Content, chunk.DocumentId, document.Kind })
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                state.KnowledgeCompleted = true;
                await SaveStateAsync(state, ct);
                await PublishProgressAsync(state, ct);
                return;
            }

            var embeddings = await _embedding.EmbedBatchAsync(batch.Select(item => item.Content).ToList(), ct);
            var records = batch.Select((item, index) => new VectorRecord
            {
                Id = item.ExternalId,
                Scope = item.Kind == KnowledgeItemKind.Image ? "knowledge-image" : "knowledge",
                Content = item.Content,
                Embedding = embeddings[index],
                Metadata = new()
                {
                    ["documentId"] = item.DocumentId.ToString(),
                    ["embeddingProfile"] = state.Profile
                }
            });
            await _vectors.UpsertBatchAsync(records, ct);
            state.KnowledgeCursor = batch[^1].Id;
            await SaveStateAsync(state, ct);
            await PublishProgressAsync(state, ct);
        }
    }

    private async Task RebuildMemoryAsync(EmbeddingReindexState state, CancellationToken ct)
    {
        while (true)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var batch = await db.MemoryEntries.AsNoTracking()
                .Where(entry => entry.Id > state.MemoryCursor && entry.ExternalId != string.Empty)
                .OrderBy(entry => entry.Id)
                .Select(entry => new { entry.Id, entry.ExternalId, entry.RoleId, entry.Content })
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                state.MemoryCompleted = true;
                await SaveStateAsync(state, ct);
                await PublishProgressAsync(state, ct);
                return;
            }

            var embeddings = await _embedding.EmbedBatchAsync(batch.Select(item => item.Content).ToList(), ct);
            var records = batch.Select((item, index) => new VectorRecord
            {
                Id = item.ExternalId,
                Scope = "memory:shared",
                Content = item.Content,
                Embedding = embeddings[index],
                Metadata = new()
                {
                    ["sourceRoleId"] = item.RoleId.ToString(),
                    ["embeddingProfile"] = state.Profile
                }
            });
            await _vectors.UpsertBatchAsync(records, ct);

            var ids = batch.Select(item => item.Id).ToList();
            await using var updateDb = await _factory.CreateDbContextAsync(ct);
            await updateDb.MemoryEntries.Where(entry => ids.Contains(entry.Id)).ExecuteUpdateAsync(
                setters => setters.SetProperty(entry => entry.IndexStatus, MemoryIndexStatus.Indexed), ct);
            state.MemoryCursor = batch[^1].Id;
            await SaveStateAsync(state, ct);
            await PublishProgressAsync(state, ct);
        }
    }

    public Task<EmbeddingReindexState?> GetStateAsync(CancellationToken ct = default) =>
        LoadStateAsync(ct);

    public async Task<EmbeddingIndexProgress?> GetProgressAsync(CancellationToken ct = default)
    {
        var state = await LoadStateAsync(ct);
        if (state is null) return null;

        await using var db = await _factory.CreateDbContextAsync(ct);
        var knowledgeTotal = await db.KnowledgeChunks.CountAsync(ct);
        var memoryTotal = await db.MemoryEntries.CountAsync(entry => entry.ExternalId != string.Empty, ct);
        var knowledgeDone = state.KnowledgeCompleted
            ? knowledgeTotal
            : await db.KnowledgeChunks.CountAsync(chunk => chunk.Id <= state.KnowledgeCursor, ct);
        var memoryDone = state.MemoryCompleted
            ? memoryTotal
            : await db.MemoryEntries.CountAsync(
                entry => entry.ExternalId != string.Empty && entry.Id <= state.MemoryCursor, ct);
        return new EmbeddingIndexProgress(
            state.Profile,
            knowledgeDone,
            knowledgeTotal,
            memoryDone,
            memoryTotal,
            state.KnowledgeCompleted,
            state.MemoryCompleted);
    }

    public async Task<EmbeddingReindexState> MarkPendingAsync(string profile, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile))
            throw new ArgumentException("Embedding profile fingerprint is required.", nameof(profile));

        await _runGate.WaitAsync(ct);
        try
        {
            var existing = await LoadStateAsync(ct);
            if (existing is not null && string.Equals(existing.Profile, profile, StringComparison.Ordinal))
                return existing;

            var state = new EmbeddingReindexState { Profile = profile };
            await SaveStateAsync(state, ct);
            await PublishProgressAsync(state, ct);
            return state;
        }
        finally
        {
            _runGate.Release();
        }
    }

    private async Task PublishProgressAsync(EmbeddingReindexState state, CancellationToken ct)
    {
        try
        {
            var snapshot = await GetProgressAsync(ct);
            if (snapshot is not null)
                ProgressChanged?.Invoke(this, snapshot);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to publish embedding reindex progress.");
        }
    }

    private async Task<EmbeddingReindexState?> LoadStateAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var value = await db.Settings.AsNoTracking()
            .Where(item => item.Key == EmbeddingProfile.ReindexStateKey)
            .Select(item => item.Value)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return JsonSerializer.Deserialize<EmbeddingReindexState>(value, JsonOptions); }
        catch (JsonException) { return null; }
    }

    private async Task SaveStateAsync(EmbeddingReindexState state, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = await db.Settings.FirstOrDefaultAsync(
            item => item.Key == EmbeddingProfile.ReindexStateKey, ct);
        var json = JsonSerializer.Serialize(state, JsonOptions);
        if (row is null)
            db.Settings.Add(new Setting { Key = EmbeddingProfile.ReindexStateKey, Value = json });
        else
            row.Value = json;
        await db.SaveChangesAsync(ct);
    }
}
