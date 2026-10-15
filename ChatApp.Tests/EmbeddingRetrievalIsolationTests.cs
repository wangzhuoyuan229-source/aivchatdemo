using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public class EmbeddingRetrievalIsolationTests
{
    [Fact]
    public async Task SharedMemoryRecallDefersWhileReindexIsIncomplete()
    {
        var settings = new AiSettings
        {
            UseUnifiedApi = true,
            ApiBaseUrl = "https://api.siliconflow.cn/v1",
            EmbeddingModel = AiSettings.DefaultEmbeddingModel
        };
        var maintenance = new FixedMaintenanceService(new EmbeddingReindexState
        {
            Profile = EmbeddingProfile.CreateFingerprint(settings),
            Completed = false
        });
        var embedding = new CountingEmbeddingService();
        var service = new MemoryService(
            null!,
            embedding,
            null!,
            null!,
            new FixedConfigurationService(settings),
            NullLogger<MemoryService>.Instance,
            maintenance);

        var hits = await service.RecallSharedAsync("旧模型中的记忆");

        Assert.Empty(hits);
        Assert.Equal(0, embedding.EmbedCalls);
        Assert.Equal(0, embedding.QueryCalls);
    }

    [Fact]
    public async Task CompletedReindexStateAllowsMemoryRecall()
    {
        var settings = new AiSettings
        {
            UseUnifiedApi = true,
            ApiBaseUrl = "https://api.siliconflow.cn/v1",
            EmbeddingModel = AiSettings.DefaultEmbeddingModel
        };
        var profile = EmbeddingProfile.CreateFingerprint(settings);
        var maintenance = new FixedMaintenanceService(new EmbeddingReindexState
        {
            Profile = profile,
            KnowledgeCompleted = true,
            MemoryCompleted = true,
            Completed = true
        });
        var vectors = new RecordingVectorStore();
        var embedding = new CountingEmbeddingService();
        var service = new MemoryService(
            null!,
            embedding,
            vectors,
            null!,
            new FixedConfigurationService(settings),
            NullLogger<MemoryService>.Instance,
            maintenance);

        var hits = await service.RecallSharedAsync("当前模型的记忆");

        Assert.Empty(hits);
        Assert.Equal(0, embedding.EmbedCalls);
        Assert.Equal(1, embedding.QueryCalls);
        Assert.Equal(profile, vectors.LastRequiredProfile);
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class FixedMaintenanceService(EmbeddingReindexState state) : IEmbeddingIndexMaintenanceService
    {
        public event EventHandler<EmbeddingIndexProgress>? ProgressChanged { add { } remove { } }

        public Task RebuildPendingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<EmbeddingReindexState?> GetStateAsync(CancellationToken ct = default) =>
            Task.FromResult<EmbeddingReindexState?>(state);
        public Task<EmbeddingIndexProgress?> GetProgressAsync(CancellationToken ct = default) =>
            Task.FromResult<EmbeddingIndexProgress?>(null);
        public Task<EmbeddingReindexState> MarkPendingAsync(string profile, CancellationToken ct = default) =>
            Task.FromResult(new EmbeddingReindexState { Profile = profile });
    }

    private sealed class CountingEmbeddingService : IEmbeddingService
    {
        public int EmbedCalls { get; private set; }
        public int QueryCalls { get; private set; }

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken ct = default)
        {
            QueryCalls++;
            return Task.FromResult(new[] { 1f, 0f });
        }

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
        {
            EmbedCalls++;
            return Task.FromResult(new[] { 1f, 0f });
        }

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingVectorStore : IVectorStore
    {
        public string? LastRequiredProfile { get; private set; }

        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
            float[] queryVector,
            string scope,
            int topK,
            double minScore = 0,
            IReadOnlySet<string>? allowedIds = null,
            string? requiredProfile = null,
            CancellationToken ct = default)
        {
            LastRequiredProfile = requiredProfile;
            return Task.FromResult<IReadOnlyList<VectorSearchHit>>(Array.Empty<VectorSearchHit>());
        }

        public Task UpsertAsync(VectorRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpsertBatchAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteByScopeAsync(string scope, CancellationToken ct = default) => Task.CompletedTask;
    }
}
