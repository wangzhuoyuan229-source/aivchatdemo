using System.Text.Json;
using ChatApp.AI.SemanticKernel;
using ChatApp.Core.Models;
using ChatApp.Core.Services;
using ChatApp.Core.Settings;
using ChatApp.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatApp.Tests;

public class EmbeddingIndexMaintenanceServiceTests
{
    [Fact]
    public async Task RebuildPendingAsyncRebuildsKnowledgeAndMemoryAndCompletesState()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            var profile = EmbeddingProfile.CreateFingerprint(settings);
            await SeedAsync(options, profile);

            var factory = new TestDbContextFactory(options);
            var embeddings = new CountingEmbeddingService();
            var vectors = new RecordingVectorStore();
            var service = new EmbeddingIndexMaintenanceService(
                factory,
                new FixedConfigurationService(settings),
                embeddings,
                vectors,
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            await service.RebuildPendingAsync();
            await service.RebuildPendingAsync();

            Assert.Equal(2, embeddings.BatchCalls);
            Assert.Equal(2, vectors.Batches.Count);

            var knowledgeBatch = vectors.Batches[0];
            Assert.Equal(3, knowledgeBatch.Count);
            Assert.Contains(knowledgeBatch, item => item.Scope == "knowledge" && item.Id == "doc1_chunk0");
            Assert.Contains(knowledgeBatch, item => item.Scope == "knowledge" && item.Id == "doc1_chunk1");
            Assert.Contains(knowledgeBatch, item => item.Scope == "knowledge-image" && item.Id == "image_doc2");

            var memoryBatch = vectors.Batches[1];
            Assert.Single(memoryBatch);
            Assert.Equal("memory:shared", memoryBatch[0].Scope);
            Assert.Equal("mem:1", memoryBatch[0].Id);
            Assert.Equal("7", memoryBatch[0].Metadata["sourceRoleId"]);

            await using (var db = new AppDbContext(options))
            {
                Assert.Equal(MemoryIndexStatus.Indexed,
                    (await db.MemoryEntries.SingleAsync(item => item.Id == 1)).IndexStatus);

                var state = await ReadStateAsync(db);
                Assert.True(state.Completed);
                Assert.True(state.KnowledgeCompleted);
                Assert.True(state.MemoryCompleted);
                Assert.Equal(profile, state.Profile);
            }
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task RebuildPendingAsyncWaitsUntilEmbeddingProviderIsConfigured()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            settings.EmbeddingModel = string.Empty;
            await SeedAsync(options, EmbeddingProfile.CreateFingerprint(settings));

            var embeddings = new CountingEmbeddingService();
            var vectors = new RecordingVectorStore();
            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                new FixedConfigurationService(settings),
                embeddings,
                vectors,
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            await service.RebuildPendingAsync();

            Assert.Equal(0, embeddings.BatchCalls);
            Assert.Empty(vectors.Batches);
            await using var db = new AppDbContext(options);
            var state = await ReadStateAsync(db);
            Assert.False(state.Completed);
            Assert.False(state.KnowledgeCompleted);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task RebuildPendingAsyncIsResumableAfterEmbeddingFailure()
    {
        var path = NewDatabasePath();
        try
        {
            var options = CreateOptions(path);
            var settings = ConfiguredSettings();
            await SeedAsync(options, EmbeddingProfile.CreateFingerprint(settings));

            var failing = new FailingThenFixedEmbeddingService();
            var vectors = new RecordingVectorStore();
            var service = new EmbeddingIndexMaintenanceService(
                new TestDbContextFactory(options),
                new FixedConfigurationService(settings),
                failing,
                vectors,
                NullLogger<EmbeddingIndexMaintenanceService>.Instance);

            await service.RebuildPendingAsync();
            Assert.Equal(1, failing.CallsBeforeFix);
            Assert.Empty(vectors.Batches);

            await service.RebuildPendingAsync();
            Assert.Equal(3, failing.CallsBeforeFix);
            Assert.Equal(2, vectors.Batches.Count);

            await using var db = new AppDbContext(options);
            Assert.True((await ReadStateAsync(db)).Completed);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static AiSettings ConfiguredSettings() => new()
    {
        UseUnifiedApi = true,
        ApiBaseUrl = "https://api.siliconflow.cn/v1",
        ApiKey = "test-key",
        ChatModel = AiSettings.DefaultChatModel,
        EmbeddingModel = AiSettings.DefaultEmbeddingModel,
        VisionModel = AiSettings.DefaultVisionModel
    };

    private static async Task SeedAsync(DbContextOptions<AppDbContext> options, string profile)
    {
        await using var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var textDocument = new KnowledgeDocument { Id = 1, Title = "文本", ChunkCount = 2 };
        var imageDocument = new KnowledgeDocument
        {
            Id = 2,
            Title = "图片",
            ChunkCount = 1,
            Kind = KnowledgeItemKind.Image
        };
        db.KnowledgeDocuments.AddRange(textDocument, imageDocument);
        db.KnowledgeChunks.AddRange(
            new KnowledgeChunk { Id = 1, DocumentId = 1, ChunkIndex = 0, Content = "知识一", ExternalId = "doc1_chunk0" },
            new KnowledgeChunk { Id = 2, DocumentId = 1, ChunkIndex = 1, Content = "知识二", ExternalId = "doc1_chunk1" },
            new KnowledgeChunk { Id = 3, DocumentId = 2, ChunkIndex = 0, Content = "图片描述", ExternalId = "image_doc2" });
        db.MemoryEntries.Add(new MemoryEntry
        {
            Id = 1,
            RoleId = 7,
            Content = "记忆内容",
            ExternalId = "mem:1",
            IndexStatus = MemoryIndexStatus.Pending
        });
        db.Settings.Add(new Setting
        {
            Key = EmbeddingProfile.ReindexStateKey,
            Value = JsonSerializer.Serialize(new EmbeddingReindexState
            {
                Profile = profile,
                KnowledgeCompleted = false,
                MemoryCompleted = false
            }, JsonOpts)
        });
        await db.SaveChangesAsync();
    }

    private static async Task<EmbeddingReindexState> ReadStateAsync(AppDbContext db)
    {
        var row = await db.Settings.SingleAsync(
            item => item.Key == EmbeddingProfile.ReindexStateKey);
        return JsonSerializer.Deserialize<EmbeddingReindexState>(row.Value, JsonOpts)!;
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static DbContextOptions<AppDbContext> CreateOptions(string path) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .Options;

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"chatapp-reindex-{Guid.NewGuid():N}.db");

    private static void DeleteDatabase(string path)
    {
        foreach (var candidate in new[] { path, $"{path}-wal", $"{path}-shm" })
            if (File.Exists(candidate)) File.Delete(candidate);
    }

    private sealed class TestDbContextFactory(DbContextOptions<AppDbContext> options)
        : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class FixedConfigurationService(AiSettings settings) : IConfigurationService
    {
        public Task<AiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(settings);
        public Task SaveAsync(AiSettings value, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> IsConfiguredAsync(CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class CountingEmbeddingService : IEmbeddingService
    {
        public int BatchCalls { get; private set; }

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(Vector());

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default)
        {
            BatchCalls++;
            return Task.FromResult<IReadOnlyList<float[]>>(
                texts.Select(_ => Vector()).ToList());
        }

        private static float[] Vector() => new[] { 1f, 0f };
    }

    private sealed class FailingThenFixedEmbeddingService : IEmbeddingService
    {
        public int CallsBeforeFix { get; private set; }

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default) =>
            Task.FromResult(new[] { 1f, 0f });

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts,
            CancellationToken ct = default)
        {
            CallsBeforeFix++;
            if (CallsBeforeFix == 1)
                throw new InvalidOperationException("simulated provider failure");
            return Task.FromResult<IReadOnlyList<float[]>>(
                texts.Select(_ => new[] { 1f, 0f }).ToList());
        }
    }

    private sealed class RecordingVectorStore : IVectorStore
    {
        public List<List<VectorRecord>> Batches { get; } = new();

        public Task UpsertAsync(VectorRecord record, CancellationToken ct = default)
        {
            Batches.Add(new List<VectorRecord> { record });
            return Task.CompletedTask;
        }

        public Task UpsertBatchAsync(IEnumerable<VectorRecord> records, CancellationToken ct = default)
        {
            Batches.Add(records.ToList());
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VectorSearchHit>> SearchAsync(
            float[] queryVector,
            string scope,
            int topK,
            double minScore = 0,
            IReadOnlySet<string>? allowedIds = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchHit>>(Array.Empty<VectorSearchHit>());

        public Task DeleteAsync(string id, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteByScopeAsync(string scope, CancellationToken ct = default) => Task.CompletedTask;
    }
}
